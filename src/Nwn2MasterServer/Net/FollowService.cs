// Hears of servers from the mirrors in Follow: every 30 seconds each one's list is read for servers to ask
// (ServerTracker.Merge), so a server that checks in with any of them is listed on all, once it answers each.

using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Nwn2MasterServer.Tracking;

namespace Nwn2MasterServer.Net;

public sealed class FollowService(IOptions<MasterOptions> options, ServerTracker tracker, TimeProvider time,
    ILogger<FollowService> log) : BackgroundService
{
    private static readonly TimeSpan MergeEvery = TimeSpan.FromSeconds(30);

    // Every server a list can hold at 8 KB each. The live mirrors' lists were 29 KB for 21 servers (2026-12-13).
    private const int MaxListBytes = ServerTracker.MaxServers * 8192;

    private readonly string[] _mirrors = options.Value.Follow;
    private readonly Dictionary<string, bool> _answering = [];
    private readonly HttpClient _http = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = MaxListBytes, // a mirror that sends more isn't read
    };

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (_mirrors.Length == 0)
            return;

        using var timer = new PeriodicTimer(MergeEvery, time);
        do
        {
            var lists = await Task.WhenAll(_mirrors.Select(mirror => FetchAsync(mirror, stop)));
            for (var i = 0; i < _mirrors.Length; i++)
                Take(_mirrors[i], lists[i]);
        }
        while (await timer.WaitForNextTickAsync(stop));
    }

    private void Take(string mirror, List<ServerState>? servers)
    {
        if (servers is not null)
            tracker.Merge(servers, mirror);

        var answered = servers is not null;
        if (_answering.TryGetValue(mirror, out var before) && before == answered)
            return;
        _answering[mirror] = answered;
        if (answered)
            log.LogInformation("Taking in the list of {Mirror}", mirror);
        else
            log.LogWarning("{Mirror} doesn't answer; its list is taken in again when it does", mirror);
    }

    private async Task<List<ServerState>?> FetchAsync(string mirror, CancellationToken stop)
    {
        try
        {
            var url = mirror.TrimEnd('/') + "/api/v1/state";
            return await _http.GetFromJsonAsync<List<ServerState>>(url, ServerStore.Json, stop);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or FormatException or InvalidOperationException
            || (e is OperationCanceledException && !stop.IsCancellationRequested))
        {
            log.LogDebug("{Mirror} didn't answer: {Error}", mirror, e.Message);
            return null;
        }
    }
}
