using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using PetroX.Api.Infrastructure;
using PetroX.Api.Services;

namespace PetroX.Api.Features.Messages;

public sealed class MessageConnections
{
    internal sealed record Connection(string Token);
    internal ConcurrentDictionary<string, Connection> Active { get; } = new();
}

/// <summary>Only a notification device token authorizes this hub; ordinary JWTs do not.</summary>
public sealed class MessageHub(MessageService service, MessageConnections connections) : Hub
{
    public override async Task OnConnectedAsync()
    {
        var token = Context.GetHttpContext()?.Request.Headers["X-PetroX-Device-Token"].ToString() ?? "";
        try { await service.PendingAsync(token, 50, Context.ConnectionAborted); }
        catch (ApiException e) { throw new HubException(e.Message); }
        connections.Active[Context.ConnectionId] = new(token);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        connections.Active.TryRemove(Context.ConnectionId, out _);
        await base.OnDisconnectedAsync(exception);
    }

    // Called after connection/reconnection. The database queue is authoritative when events are missed.
    public async Task Ready()
    {
        if (!connections.Active.TryGetValue(Context.ConnectionId, out var connection))
            throw new HubException("جهاز الإشعارات غير مفعل.");
        var items = await service.PendingAsync(connection.Token, 50, Context.ConnectionAborted);
        await Clients.Caller.SendAsync("PendingMessages", new { items }, Context.ConnectionAborted);
    }
}
