// What the tests share: the check, a clock they set, and the master's parts built without a host.

using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Nwn2MasterServer.Net;
using Nwn2MasterServer.Protocol;
using Nwn2MasterServer.Tracking;

namespace Nwn2MasterServer.Tests;

public static class Checks
{
    public static int Failures { get; private set; }

    public static void Check(bool ok, string what)
    {
        if (ok)
            return;
        Failures++;
        Console.WriteLine($"FAILED: {what}");
    }
}

/// A clock the tests set. Timers still run on real time (TimeProvider's own CreateTimer), so a service's polls go on
/// while the time it reads stays where the test put it.
public sealed class Clock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 13, 12, 0, 30, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}

public static class Fakes
{
    public static AlertService Alerts(TimeProvider time, string webhook = "") =>
        new(Options.Create(new MasterOptions { AlertWebhook = webhook }), time, NullLogger<AlertService>.Instance);

    public static ServerTracker Tracker(TimeProvider time, AlertService? alerts = null) =>
        new(time, alerts ?? Alerts(time), NullLogger<ServerTracker>.Instance);

    public static IPEndPoint At(string address, int port) => new(IPAddress.Parse(address), port);

    /// Addresses in 198.18.0.0/15, the benchmarking range.
    public static IPEndPoint Bench(int n, int port) =>
        new(new IPAddress([198, 18, (byte)(n / 256), (byte)(n % 256)]), port);

    public static ServerInfo Info(int port) =>
        new((ushort)port, false, 1, 30, 1, 64, false, 0, false, false, false, false, 3, "Module", 1765);

    /// A server as another mirror's /api/v1/state has it: listed, last heard from at seen.
    public static ServerState Peers(IPEndPoint endpoint, DateTimeOffset seen, string name, string? invite = null) =>
        new()
        {
            Endpoint = endpoint,
            Name = name,
            Info = Info(endpoint.Port) with { ActivePlayers = 255 },
            Report = invite is null ? null : new ServerReport(invite),
            Online = true,
            FirstSeen = seen,
            LastSeen = seen,
        };

    public static string Describe(IEnumerable<ServerState> servers) =>
        "[" + string.Join("; ", servers.Select(DescribeOne)) + "]";

    private static string DescribeOne(ServerState s) =>
        $"{s.Endpoint} \"{s.Name[..Math.Min(s.Name.Length, 40)]}\" online={s.Online} "
        + $"report={s.Report?.DiscordInvite ?? "none"}";

    /// A string with a 1-byte length.
    public static byte[] Str8(string text) => [(byte)Encoding.UTF8.GetByteCount(text), .. Encoding.UTF8.GetBytes(text)];

    /// A string with a 4-byte length.
    public static byte[] Str32(string text) =>
        [.. BitConverter.GetBytes(Encoding.UTF8.GetByteCount(text)), .. Encoding.UTF8.GetBytes(text)];

    public static byte[] Word(int value) => [(byte)value, (byte)(value >> 8)];
}
