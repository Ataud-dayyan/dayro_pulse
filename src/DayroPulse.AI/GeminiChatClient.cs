using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using DayroPulse.Core.Configuration;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace DayroPulse.AI;

/// <summary>
/// Provider-agnostic <see cref="IChatClient"/> targeting Google Gemini Flash with full
/// OpenAPI schema normalization (single-string types, empty-param omission) and
/// Gemini thinking-model <c>thoughtSignature</c> round-tripping on tool calls.
/// </summary>
public sealed class GeminiChatClient(
    IHttpClientFactory httpClientFactory,
    IOptions<AiOptions> options) : IChatClient
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public ChatClientMetadata Metadata => new("GoogleGemini", new Uri(options.Value.GeminiEndpoint), options.Value.Model);

    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? chatOptions = null,
        CancellationToken cancellationToken = default)
    {
        var cfg = options.Value;
        if (string.IsNullOrWhiteSpace(cfg.GeminiApiKey))
            throw new InvalidOperationException("Google Gemini API key is not configured.");

        var model = chatOptions?.ModelId ?? cfg.Model;
        var url = $"{cfg.GeminiEndpoint.TrimEnd('/')}/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(cfg.GeminiApiKey)}";
        var payload = BuildGeminiRequest(messages.ToList(), chatOptions);
        var client = httpClientFactory.CreateClient("GeminiApi");

        using var response = await client.PostAsJsonAsync(url, payload, JsonOpts, cancellationToken);
        var rawBody = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Gemini API error ({(int)response.StatusCode}): {rawBody}");

        return ParseGeminiResponse(rawBody, model);
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? chatOptions = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var full = await GetResponseAsync(messages, chatOptions, cancellationToken);
        foreach (var msg in full.Messages)
            yield return new ChatResponseUpdate(msg.Role, msg.Contents) { ModelId = full.ModelId, FinishReason = full.FinishReason };
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType == typeof(ChatClientMetadata) ? Metadata : serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() { }

    internal static JsonObject BuildGeminiRequest(IReadOnlyList<ChatMessage> messages, ChatOptions? chatOptions)
    {
        var root = new JsonObject();
        var systemParts = new JsonArray();
        var contents = new JsonArray();

        if (!string.IsNullOrWhiteSpace(chatOptions?.Instructions))
            systemParts.Add(new JsonObject { ["text"] = chatOptions.Instructions });

        foreach (var msg in messages)
        {
            if (msg.Role == ChatRole.System)
            {
                if (!string.IsNullOrWhiteSpace(msg.Text))
                    systemParts.Add(new JsonObject { ["text"] = msg.Text });
                continue;
            }

            var parts = new JsonArray();
            var geminiRole = msg.Role == ChatRole.Assistant ? "model" : "user";

            foreach (var content in msg.Contents)
            {
                switch (content)
                {
                    case TextContent tc when !string.IsNullOrEmpty(tc.Text):
                        parts.Add(new JsonObject { ["text"] = tc.Text });
                        break;

                    case FunctionCallContent fc:
                        var argsNode = fc.Arguments is not null
                            ? JsonSerializer.SerializeToNode(fc.Arguments, JsonOpts)
                            : new JsonObject();
                        var fcPart = new JsonObject
                        {
                            ["functionCall"] = new JsonObject { ["name"] = fc.Name, ["args"] = argsNode }
                        };
                        if (fc.AdditionalProperties?.TryGetValue("thoughtSignature", out var sigObj) == true &&
                            sigObj is string sig && !string.IsNullOrEmpty(sig))
                        {
                            fcPart["thoughtSignature"] = sig;
                        }
                        parts.Add(fcPart);
                        break;

                    case FunctionResultContent fr:
                        geminiRole = "user";
                        var resultJson = fr.Result is string s
                            ? new JsonObject { ["result"] = s }
                            : new JsonObject { ["result"] = JsonSerializer.SerializeToNode(fr.Result, JsonOpts) };
                        parts.Add(new JsonObject
                        {
                            ["functionResponse"] = new JsonObject { ["name"] = fr.CallId, ["response"] = resultJson }
                        });
                        break;
                }
            }

            if (parts.Count > 0)
                contents.Add(new JsonObject { ["role"] = geminiRole, ["parts"] = parts });
        }

        if (systemParts.Count > 0)
            root["systemInstruction"] = new JsonObject { ["parts"] = systemParts };

        root["contents"] = contents;

        if (chatOptions?.Tools is { Count: > 0 })
        {
            var declarations = new JsonArray();
            foreach (var tool in chatOptions.Tools.OfType<AIFunction>())
            {
                var decl = new JsonObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description ?? tool.Name
                };

                var schemaNode = JsonNode.Parse(tool.JsonSchema.GetRawText());
                if (schemaNode is JsonObject schemaObj)
                {
                    CleanGeminiSchema(schemaObj);
                    if (schemaObj.TryGetPropertyValue("properties", out var props) && props is JsonObject pObj && pObj.Count > 0)
                        decl["parameters"] = schemaObj;
                }

                declarations.Add(decl);
            }

            if (declarations.Count > 0)
                root["tools"] = new JsonArray { new JsonObject { ["functionDeclarations"] = declarations } };
        }

        return root;
    }

    internal static void CleanGeminiSchema(JsonObject obj)
    {
        obj.Remove("$schema");
        obj.Remove("additionalProperties");
        obj.Remove("default");
        obj.Remove("title");

        if (obj.TryGetPropertyValue("type", out var typeNode) && typeNode is JsonArray typeArr)
        {
            string? resolved = null;
            var nullable = false;
            foreach (var item in typeArr)
            {
                var val = item?.GetValue<string>();
                if (string.Equals(val, "null", StringComparison.OrdinalIgnoreCase)) nullable = true;
                else if (resolved is null && !string.IsNullOrWhiteSpace(val)) resolved = val;
            }
            obj["type"] = resolved ?? "string";
            if (nullable) obj["nullable"] = true;
        }

        if (obj.TryGetPropertyValue("properties", out var propsNode) && propsNode is JsonObject propsObj)
            foreach (var kvp in propsObj)
                if (kvp.Value is JsonObject child) CleanGeminiSchema(child);

        if (obj.TryGetPropertyValue("items", out var itemsNode) && itemsNode is JsonObject itemsObj)
            CleanGeminiSchema(itemsObj);
    }

    internal static ChatResponse ParseGeminiResponse(string rawJson, string model)
    {
        using var doc = JsonDocument.Parse(rawJson);
        var contents = new List<AIContent>();

        if (doc.RootElement.TryGetProperty("candidates", out var candidates) && candidates.GetArrayLength() > 0)
        {
            var first = candidates[0];
            if (first.TryGetProperty("content", out var contentEl) &&
                contentEl.TryGetProperty("parts", out var partsEl))
            {
                foreach (var part in partsEl.EnumerateArray())
                {
                    if (part.TryGetProperty("thought", out var thoughtEl) && thoughtEl.ValueKind == JsonValueKind.True)
                        continue;

                    if (part.TryGetProperty("text", out var textEl))
                    {
                        var text = textEl.GetString();
                        if (!string.IsNullOrEmpty(text)) contents.Add(new TextContent(text));
                    }
                    else if (part.TryGetProperty("functionCall", out var fcEl))
                    {
                        var name = fcEl.GetProperty("name").GetString() ?? string.Empty;
                        var args = new Dictionary<string, object?>();
                        if (fcEl.TryGetProperty("args", out var argsEl) && argsEl.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var prop in argsEl.EnumerateObject())
                            {
                                args[prop.Name] = prop.Value.ValueKind switch
                                {
                                    JsonValueKind.String => prop.Value.GetString(),
                                    JsonValueKind.Number => prop.Value.TryGetInt32(out var i) ? i : prop.Value.GetDouble(),
                                    JsonValueKind.True => true,
                                    JsonValueKind.False => false,
                                    _ => prop.Value.GetRawText()
                                };
                            }
                        }

                        var fcContent = new FunctionCallContent(name, name, args);
                        if ((part.TryGetProperty("thoughtSignature", out var sigEl) ||
                             part.TryGetProperty("thought_signature", out sigEl)) &&
                            sigEl.ValueKind == JsonValueKind.String)
                        {
                            fcContent.AdditionalProperties = new AdditionalPropertiesDictionary { ["thoughtSignature"] = sigEl.GetString() };
                        }
                        contents.Add(fcContent);
                    }
                }
            }
        }

        if (contents.Count == 0)
            contents.Add(new TextContent("I could not generate a response for that request."));

        return new ChatResponse(new ChatMessage(ChatRole.Assistant, contents)) { ModelId = model };
    }
}
