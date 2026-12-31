using DayroPulse.Core.Entities;
using DayroPulse.Core.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace DayroPulse.Web.Hubs;

[Authorize]
public sealed class NotificationHub : Hub { }

public sealed class InProcessNotificationBus
{
    public event Action<Guid, Notification>? OnNotification;
    public void Publish(Guid userId, Notification notification) => OnNotification?.Invoke(userId, notification);
}

public sealed class SignalRRealtimeNotificationPublisher(
    IHubContext<NotificationHub> hubContext,
    InProcessNotificationBus bus) : IRealtimeNotificationPublisher
{
    public async Task PublishToUserAsync(Guid userId, Notification notification, CancellationToken ct = default)
    {
        bus.Publish(userId, notification);
        await hubContext.Clients.User(userId.ToString()).SendAsync("NotificationReceived", notification, ct);
    }
}
