using Microsoft.AspNetCore.SignalR;
using PetroX.Api.Features.Messages;
using PetroX.Api.Infrastructure;

namespace PetroX.Api.Services;

/// <summary>The server alone owns recurring queue queries. Android waits for SignalR events.</summary>
public sealed class MessageNotifier(IServiceScopeFactory scopes, IHubContext<MessageHub> hub,
    MessageConnections connections, IConfiguration configuration, ILogger<MessageNotifier> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var seconds = Math.Clamp(configuration.GetValue("Messaging:ScanIntervalSeconds", 5), 1, 3600);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(seconds));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            foreach (var pair in connections.Active.ToArray())
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var items = await scope.ServiceProvider.GetRequiredService<MessageService>().PendingAsync(pair.Value.Token, 50, stoppingToken);
                    // Re-deliver pending batches even when unchanged. The durable client queue
                    // deduplicates in-flight work and retries failures; a released lease must
                    // not require an unrelated new financial message to wake the sender.
                    await hub.Clients.Client(pair.Key).SendAsync("PendingMessages", new { items }, stoppingToken);
                }
                catch (ApiException e) when (e.HttpStatus is 401 or 403)
                {
                    connections.Active.TryRemove(pair.Key, out _);
                    await hub.Clients.Client(pair.Key).SendAsync("DeviceRevoked", new { message = e.Message }, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch (Exception e)
                {
                    // Never include a device token or financial payload in logs.
                    logger.LogWarning("Notification queue scan deferred. Error type={ErrorType}", e.GetType().Name);
                }
            }
        }
    }
}
