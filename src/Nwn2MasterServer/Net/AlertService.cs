// Alerts are what a person may want to act on, by adding an address to data/blocked.txt: a new
// server, a flood of check-ins, an address or the list at its limit. Each is logged, and with
// AlertWebhook set also posted to Discord, gathered every 10 seconds, well inside a webhook's
// 30 messages a minute.

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Options;

namespace Nwn2MasterServer.Net;

public sealed class AlertService(IOptions<MasterOptions> options, TimeProvider time, ILogger<AlertService> log)
    : BackgroundService
{
    private static readonly TimeSpan SendEvery = TimeSpan.FromSeconds(10);
    private const int MaxQueued = 100; // past this, alerts are only logged until the queue empties
    private const int MaxMessage = 2000; // characters in one Discord message

    private readonly string _webhook = options.Value.AlertWebhook;
    private readonly Channel<string> _queue = Channel.CreateBounded<string>(
        new BoundedChannelOptions(MaxQueued) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public void Post(string alert)
    {
        log.LogWarning("{Alert}", alert);
        if (_webhook.Length > 0)
            _queue.Writer.TryWrite(Fit(alert));
    }

    /// Cut to fit a message with its line break, so a long alert can't hold up the ones after it.
    private static string Fit(string alert)
    {
        if (alert.Length < MaxMessage)
            return alert;
        var end = MaxMessage - "...\n".Length;
        if (char.IsHighSurrogate(alert[end - 1]))
            end--;
        return alert[..end] + "...";
    }

    /// Server text as inline code, so no markdown, link or line break in it takes effect.
    public static string Quote(string text) =>
        "`" + new string(text.Select(c => c == '`' || IsHidden(c) ? ' ' : c).ToArray()) + "`";

    // Control characters, and format ones such as right-to-left overrides.
    private static bool IsHidden(char c) =>
        char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (_webhook.Length == 0)
            return;

        using var timer = new PeriodicTimer(SendEvery, time);
        while (await timer.WaitForNextTickAsync(stop))
        {
            if (TakeMessage() is { Length: > 0 } message)
                await SendAsync(message, stop);
        }
    }

    /// As many queued alerts as fit in one message, one a line. Each fits in one (Fit).
    internal string TakeMessage()
    {
        var message = new StringBuilder();
        while (_queue.Reader.TryPeek(out var alert) && message.Length + alert.Length < MaxMessage)
        {
            _queue.Reader.TryRead(out _);
            message.Append(alert).Append('\n');
        }
        return message.ToString();
    }

    private async Task SendAsync(string message, CancellationToken stop)
    {
        try
        {
            // No mention pings anyone, whatever a server's name holds.
            var body = JsonSerializer.Serialize(new { content = message, allowed_mentions = new { parse = Array.Empty<string>() } });
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await _http.PostAsync(_webhook, content, stop);
            if (!response.IsSuccessStatusCode)
                log.LogWarning("The alert webhook answered {Status}", (int)response.StatusCode);
        }
        catch (Exception e) when (e is HttpRequestException or FormatException or InvalidOperationException
            || (e is OperationCanceledException && !stop.IsCancellationRequested))
        {
            log.LogWarning("The alert webhook didn't answer: {Error}", e.Message);
        }
    }
}
