// Keeps one mirror polling. A mirror with a Follow list copies the list from the first of those
// that answers, and polls for itself only while none does.

using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Nwn2MasterServer.Tracking;

namespace Nwn2MasterServer.Net;

public sealed class FollowService(IOptions<MasterOptions> options, ServerTracker tracker, TimeProvider time,
    ILogger<FollowService> log) : BackgroundService
{
    private static readonly TimeSpan CopyEvery = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan TakeOverAfter = TimeSpan.FromMinutes(2); // well inside the 5 minutes to offline

    private readonly string[] _mirrors = options.Value.Follow;
    private readonly HttpClient _http = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (_mirrors.Length == 0)
            return;

        string? following = null;
        var lastCopy = time.GetUtcNow();
        using var timer = new PeriodicTimer(CopyEvery, time);
        do
        {
            var (mirror, servers) = await CopyAsync(stop);
            if (servers is not null)
            {
                tracker.Follow(servers);
                lastCopy = time.GetUtcNow();
                if (mirror != following)
                    log.LogInformation("Following {Mirror}", following = mirror);
            }
            else if (time.GetUtcNow() - lastCopy >= TakeOverAfter)
            {
                tracker.TakeOver();
                following = null;
            }
        }
        while (await timer.WaitForNextTickAsync(stop));
    }

    private async Task<(string? Mirror, List<ServerState>? Servers)> CopyAsync(CancellationToken stop)
    {
        foreach (var mirror in _mirrors)
        {
            try
            {
                var url = mirror.TrimEnd('/') + "/api/v1/state";
                // An empty list is a mirror that has only just started, not an empty game.
                if (await _http.GetFromJsonAsync<List<ServerState>>(url, ServerStore.Json, stop) is { Count: > 0 } servers)
                    return (mirror, servers);
            }
            catch (Exception e) when (e is HttpRequestException or JsonException or FormatException or InvalidOperationException
                || (e is OperationCanceledException && !stop.IsCancellationRequested))
            {
                log.LogDebug("{Mirror} didn't answer: {Error}", mirror, e.Message);
            }
        }
        return (null, null);
    }
}
