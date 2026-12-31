using System.Net;
using System.Runtime.CompilerServices;
using DayroPulse.AI;
using DayroPulse.Application.Services;
using DayroPulse.Core.Configuration;
using DayroPulse.Core.Entities;
using DayroPulse.Core.Enums;
using DayroPulse.Core.Interfaces;
using DayroPulse.Core.Models;
using DayroPulse.Infrastructure;
using DayroPulse.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DayroPulse.Tests;

public sealed class DayroPulseHarness : IDisposable
{
    private readonly SqliteConnection _conn;
    public DayroPulseDbContext Db { get; }
    public AccountService AccountService { get; }
    public GroupService GroupService { get; }
    public GroupMemoryService MemoryService { get; }
    public NotificationService NotificationService { get; }
    public TaskService TaskService { get; }
    public WorkloadService WorkloadService { get; }
    public AnalyticsService AnalyticsService { get; }

    public DayroPulseHarness()
    {
        _conn = new SqliteConnection("Data Source=:memory:");
        _conn.Open();
        var opts = new DbContextOptionsBuilder<DayroPulseDbContext>().UseSqlite(_conn).Options;
        Db = new DayroPulseDbContext(opts);
        Db.Database.EnsureCreated();

        var limits = Options.Create(new WorkspaceLimitsOptions
        {
            MaxGroupsCreatedPerUser = 1,
            MaxGroupsJoinedPerUser = 2,
            MaxMembersPerGroup = 25,
            MaxAiMemoryItemsPerGroup = 60
        });

        AccountService = new AccountService(Db, limits);
        NotificationService = new NotificationService(Db, new FakeDiscord(), new FakeRealtime());
        GroupService = new GroupService(Db, NotificationService, limits);
        MemoryService = new GroupMemoryService(Db, limits);
        TaskService = new TaskService(Db, NotificationService);
        WorkloadService = new WorkloadService(Db);
        AnalyticsService = new AnalyticsService(Db, TaskService);
    }

    public DayroPulseAiAssistantService CreateAi(IChatClient client) => new(
        Db, TaskService, WorkloadService, GroupService, MemoryService,
        Options.Create(new FeatureFlagsOptions { AiAssistantEnabled = true }),
        Options.Create(new AiOptions { Provider = "Gemini", Model = "gemini-2.5-flash" }),
        NullLogger<DayroPulseAiAssistantService>.Instance,
        client);

    public void Dispose() { Db.Dispose(); _conn.Dispose(); }

    private sealed class FakeDiscord : IDiscordWebhookSender
    {
        public Task<bool> SendEmbedAsync(string webhookUrl, string title, string description, int colorDecimal = 0x14B8A6, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class FakeRealtime : IRealtimeNotificationPublisher
    {
        public Task PublishToUserAsync(Guid userId, Notification notification, CancellationToken ct = default) => Task.CompletedTask;
    }
}

public sealed class DayroPulseTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task SignUp_With_JoinCode_AutoJoins_Group_And_Rejects_Invalid_Code()
    {
        using var h = new DayroPulseHarness();

        var owner = (await h.AccountService.SignUpAsync(new SignUpRequest("Alice Owner", "alice", "alice@dayro.test", "Secret123"))).Data.User;
        var group = (await h.GroupService.CreateGroupAsync(owner.Id, new CreateGroupRequest("Alpha Squad", "Core team"))).Data!;

        // Bad code fails cleanly without creating account
        var bad = await h.AccountService.SignUpAsync(new SignUpRequest("Bob Bad", "bobbad", "bobbad@dayro.test", "Secret123", "DP-WRONG"));
        Assert.False(bad.IsSuccess);
        Assert.False(await h.Db.Users.AnyAsync(u => u.Username == "bobbad"));

        // Valid code joins automatically from sign-up!
        var bob = await h.AccountService.SignUpAsync(new SignUpRequest("Bob Builder", "bob", "bob@dayro.test", "Secret123", group.JoinCode));
        Assert.True(bob.IsSuccess);
        Assert.Equal(group.GroupId, bob.Data.JoinedGroupId);

        var actor = await h.AccountService.BuildGroupActorAsync(bob.Data.User.Id);
        Assert.NotNull(actor);
        Assert.Equal(GroupRole.Member, actor!.Role);
        Assert.Equal(group.GroupId, actor.TaskGroupId);
    }

    [Fact]
    public async Task Enforces_Max_1_Created_Group_And_Max_2_Joined_Groups_Per_User()
    {
        using var h = new DayroPulseHarness();

        var u1 = (await h.AccountService.SignUpAsync(new SignUpRequest("User One", "u1", "u1@dayro.test", "Secret123"))).Data.User;
        var u2 = (await h.AccountService.SignUpAsync(new SignUpRequest("User Two", "u2", "u2@dayro.test", "Secret123"))).Data.User;
        var u3 = (await h.AccountService.SignUpAsync(new SignUpRequest("User Three", "u3", "u3@dayro.test", "Secret123"))).Data.User;

        var g1 = await h.GroupService.CreateGroupAsync(u1.Id, new CreateGroupRequest("Group 1", ""));
        Assert.True(g1.IsSuccess);

        // 2nd created group by u1 must be blocked (limit 1)
        var g1Second = await h.GroupService.CreateGroupAsync(u1.Id, new CreateGroupRequest("Group 1B", ""));
        Assert.False(g1Second.IsSuccess);

        // u1 can join a 2nd group created by u2 (total 2/2)
        var g2 = (await h.GroupService.CreateGroupAsync(u2.Id, new CreateGroupRequest("Group 2", ""))).Data!;
        var join2 = await h.GroupService.JoinGroupByCodeAsync(u1.Id, g2.JoinCode);
        Assert.True(join2.IsSuccess);

        // Joining a 3rd group created by u3 must be blocked (limit 2)
        var g3 = (await h.GroupService.CreateGroupAsync(u3.Id, new CreateGroupRequest("Group 3", ""))).Data!;
        var join3 = await h.GroupService.JoinGroupByCodeAsync(u1.Id, g3.JoinCode);
        Assert.False(join3.IsSuccess);
    }

    [Fact]
    public async Task Only_Owner_And_Admin_Can_Assign_Tasks_And_Tenants_Are_Isolated()
    {
        using var h = new DayroPulseHarness();

        var owner = (await h.AccountService.SignUpAsync(new SignUpRequest("Owner", "owner1", "o1@dayro.test", "Secret123"))).Data.User;
        var groupA = (await h.GroupService.CreateGroupAsync(owner.Id, new CreateGroupRequest("Group A", ""))).Data!;
        var member = (await h.AccountService.SignUpAsync(new SignUpRequest("Member", "mem1", "m1@dayro.test", "Secret123", groupA.JoinCode))).Data.User;

        var otherOwner = (await h.AccountService.SignUpAsync(new SignUpRequest("Other", "owner2", "o2@dayro.test", "Secret123"))).Data.User;
        var groupB = (await h.GroupService.CreateGroupAsync(otherOwner.Id, new CreateGroupRequest("Group B", ""))).Data!;

        var ownerActorA = (await h.AccountService.BuildGroupActorAsync(owner.Id, groupA.GroupId))!;
        var memberActorA = (await h.AccountService.BuildGroupActorAsync(member.Id, groupA.GroupId))!;
        var ownerActorB = (await h.AccountService.BuildGroupActorAsync(otherOwner.Id, groupB.GroupId))!;

        // Member cannot create/assign tasks
        var memberCreate = await h.TaskService.CreateTaskAsync(memberActorA, new CreateTaskRequest("Nope", "", TaskPriority.Medium, 3, null, null, null, false, [member.Id]));
        Assert.True(memberCreate.IsForbidden);

        // Owner creates multi-assignee task in Group A
        var created = await h.TaskService.CreateTaskAsync(ownerActorA, new CreateTaskRequest("Ship Pulse v1", "Specs", TaskPriority.High, 6, DateTime.UtcNow.AddDays(3), null, null, false, [owner.Id, member.Id]));
        Assert.True(created.IsSuccess);
        Assert.Equal(2, created.Data!.Assignees.Count);
        Assert.All(created.Data.Assignees, a => Assert.Equal(3, a.AllocatedEffortPoints));

        // Group B cannot see Group A's tasks
        var tasksB = await h.TaskService.GetTasksAsync(ownerActorB);
        Assert.Empty(tasksB);

        // Promoting Member -> Admin grants task assignment rights
        await h.GroupService.UpdateMemberRoleAsync(ownerActorA, member.Id, GroupRole.Admin);
        var promotedActor = (await h.AccountService.BuildGroupActorAsync(member.Id, groupA.GroupId))!;
        var adminCreate = await h.TaskService.CreateTaskAsync(promotedActor, new CreateTaskRequest("Admin Task", "", TaskPriority.Low, 2, null, null, null, false, [member.Id]));
        Assert.True(adminCreate.IsSuccess);
    }

    [Fact]
    public async Task Shared_Group_AI_Memory_Is_Shared_Across_Members_While_Chats_Stay_Private()
    {
        using var h = new DayroPulseHarness();

        var alice = (await h.AccountService.SignUpAsync(new SignUpRequest("Alice", "alice", "a@dayro.test", "Secret123"))).Data.User;
        var g = (await h.GroupService.CreateGroupAsync(alice.Id, new CreateGroupRequest("Design Lab", ""))).Data!;
        var bob = (await h.AccountService.SignUpAsync(new SignUpRequest("Bob", "bob", "b@dayro.test", "Secret123", g.JoinCode))).Data.User;

        var aliceActor = (await h.AccountService.BuildGroupActorAsync(alice.Id, g.GroupId))!;
        var bobActor = (await h.AccountService.BuildGroupActorAsync(bob.Id, g.GroupId))!;

        await h.MemoryService.AddMemoryAsync(aliceActor, MemoryCategory.Rule, "Standups are every Friday at 5pm.");

        var captureClient = new CapturingChatClient("Got it!");
        var ai = h.CreateAi(captureClient);

        // Alice chats privately; Bob chats privately — BOTH receive the shared memory, neither sees the other's messages
        await ai.ChatAsync(aliceActor, "My private question from Alice");
        await ai.ChatAsync(bobActor, "When is standup?");

        Assert.Contains("Standups are every Friday at 5pm.", captureClient.LastSystemPrompt);
        Assert.DoesNotContain("My private question from Alice", captureClient.LastJoinedMessages);

        var aliceHistory = await ai.GetPersonalHistoryAsync(aliceActor);
        var bobHistory = await ai.GetPersonalHistoryAsync(bobActor);
        Assert.Equal(2, aliceHistory.Count);
        Assert.Equal(2, bobHistory.Count);
        Assert.DoesNotContain(bobHistory, m => m.Content.Contains("Alice"));
    }

    [Fact]
    public void Gemini_Schema_And_ThoughtSignature_RoundTrip_Work_Cleanly()
    {
        var tool = AIFunctionFactory.Create((string? search, bool onlyOverdue) => "ok", "search_tasks", "Search");
        var schema = System.Text.Json.Nodes.JsonNode.Parse(tool.JsonSchema.GetRawText())!.AsObject();
        GeminiChatClient.CleanGeminiSchema(schema);
        Assert.Equal("string", schema["properties"]!["search"]!["type"]!.GetValue<string>());
        Assert.True(schema["properties"]!["search"]!["nullable"]!.GetValue<bool>());

        var raw = """{"candidates":[{"content":{"role":"model","parts":[{"functionCall":{"name":"search_tasks","args":{}},"thoughtSignature":"sig_99"}]}}]}""";
        var parsed = GeminiChatClient.ParseGeminiResponse(raw, "gemini-2.5-flash");
        var req = GeminiChatClient.BuildGeminiRequest([new ChatMessage(ChatRole.User, "hi"), parsed.Messages[0]], null);
        Assert.Equal("sig_99", req["contents"]![1]!["parts"]![0]!["thoughtSignature"]!.GetValue<string>());
    }

    [Fact]
    public async Task Theme_Persistence_And_Http_Routes_Work()
    {
        using var h = new DayroPulseHarness();
        var u = (await h.AccountService.SignUpAsync(new SignUpRequest("Theme User", "themeu", "t@dayro.test", "Secret123"))).Data.User;
        await h.AccountService.UpdatePreferredThemeAsync(u.Id, "daylight");
        var ctx = await h.AccountService.BuildAccountContextAsync(u.Id);
        Assert.Equal("daylight", ctx!.PreferredTheme);

        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/login")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/signup")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/join/DP-TEST01")).StatusCode);
    }

    [Fact]
    public void JoinCode_Normalization_Handles_Bare_Full_And_InviteLinks()
    {
        Assert.Equal("DP-7K4M9Q", DayroPulse.Application.Security.TokenCrypto.NormalizeJoinCode("7k4m9q"));
        Assert.Equal("DP-7K4M9Q", DayroPulse.Application.Security.TokenCrypto.NormalizeJoinCode("DP-7K4M9Q"));
        Assert.Equal("DP-7K4M9Q", DayroPulse.Application.Security.TokenCrypto.NormalizeJoinCode("dp-7k4m9q"));
        Assert.Equal("DP-7K4M9Q", DayroPulse.Application.Security.TokenCrypto.NormalizeJoinCode("https://dayro-pulse.onrender.com/join/DP-7K4M9Q"));
        Assert.Equal("7K4M9Q", DayroPulse.Application.Security.TokenCrypto.StripJoinCodePrefix("https://dayro-pulse.onrender.com/join/DP-7K4M9Q"));
        Assert.Equal(string.Empty, DayroPulse.Application.Security.TokenCrypto.NormalizeJoinCode("   "));
        Assert.False(DayroPulse.Application.Security.TokenCrypto.IsValidGeneratedJoinCode("CUSTOM-123"));
        Assert.True(DayroPulse.Application.Security.TokenCrypto.IsValidGeneratedJoinCode("DP-7K4M9Q"));
    }

    [Fact]
    public async Task SignUp_CreateGroup_Uses_Randomized_Code_And_Allows_Prefixless_Join()
    {
        using var h = new DayroPulseHarness();

        // Attempting to pass an invalid custom code is rejected & replaced with a server-randomized DP- code
        var createdRes = await h.AccountService.SignUpAsync(new SignUpRequest(
            "Founder One",
            "founder1",
            "founder1@dayro.test",
            "Secret123",
            JoinCode: null,
            CreateGroupName: "Dayro Core",
            CreateGroupDescription: "Launched right from signup",
            VerifiedGeneratedJoinCode: "MY-CUSTOM-CODE"));

        Assert.True(createdRes.IsSuccess);
        Assert.NotNull(createdRes.Data.JoinedGroupId);

        var ctx = await h.AccountService.BuildAccountContextAsync(createdRes.Data.User.Id);
        Assert.NotNull(ctx);
        var group = Assert.Single(ctx!.Groups);
        Assert.Equal("Dayro Core", group.Name);
        Assert.Equal(GroupRole.Owner, group.Role);
        Assert.True(DayroPulse.Application.Security.TokenCrypto.IsValidGeneratedJoinCode(group.JoinCode));
        Assert.NotEqual("MY-CUSTOM-CODE", group.JoinCode);

        // Second user signs up passing ONLY the 6-char suffix without "DP-"
        var suffixOnly = DayroPulse.Application.Security.TokenCrypto.StripJoinCodePrefix(group.JoinCode);
        var joinedRes = await h.AccountService.SignUpAsync(new SignUpRequest(
            "Member Two",
            "member2",
            "member2@dayro.test",
            "Secret123",
            JoinCode: suffixOnly));

        Assert.True(joinedRes.IsSuccess);
        Assert.Equal(group.GroupId, joinedRes.Data.JoinedGroupId);
    }

    private sealed class CapturingChatClient(string reply) : IChatClient
    {
        public string LastSystemPrompt { get; private set; } = string.Empty;
        public string LastJoinedMessages { get; private set; } = string.Empty;
        public ChatClientMetadata Metadata => new("Stub");
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var list = messages.ToList();
            LastSystemPrompt = string.Join("\n", list.Where(m => m.Role == ChatRole.System).Select(m => m.Text));
            LastJoinedMessages = string.Join("\n", list.Where(m => m.Role != ChatRole.System).Select(m => m.Text));
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, reply)));
        }
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, reply);
            await Task.CompletedTask;
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
