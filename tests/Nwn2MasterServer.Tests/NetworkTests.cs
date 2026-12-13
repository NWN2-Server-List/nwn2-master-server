// The master's sockets and Follow end to end: a master, a peer mirror and game servers, all on 127.0.0.1.

using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Nwn2MasterServer.Api;
using Nwn2MasterServer.Net;
using Nwn2MasterServer.Protocol;
using Nwn2MasterServer.Tracking;
using static Nwn2MasterServer.Tests.Checks;
using static Nwn2MasterServer.Tests.Fakes;

namespace Nwn2MasterServer.Tests;

public static class NetworkTests
{
    // Masters for the tests, away from 6121.
    private const int StatedPort = 46121;
    private const int HintedPort = 46122;
    private const int LegacyPort = 46123;

    public static async Task RunAsync()
    {
        await AReportStatingAnAddressCountsAsACheckIn();
        await AServerAPeerListsIsAskedForItsOwnReport();
        await AMirrorThatSendsTooMuchIsntRead();
        await A123ServersReportKeepsIt123();
    }

    // One check-in's token, then 300 reports stating another port: that port is asked only as often as the sender may
    // check in, 30 a minute with the check-in. Before: all 300.
    private static async Task AReportStatingAnAddressCountsAsACheckIn()
    {
        var clock = new Clock();
        await using var master = await Master.StartAsync(clock, StatedPort);
        using var sender = Loopback();
        using var stated = Loopback();
        var token = await master.CheckInAsync(sender, 5121);

        var counting = CountAsync(stated, "BMRQ", TimeSpan.FromSeconds(2));
        var report = Report(token, 5121, ("address", stated.Client.LocalEndPoint!.ToString()!));
        for (var i = 0; i < 300; i++)
            await sender.SendAsync(report, master.Endpoint);
        var asked = await counting;
        Check(asked is > 0 and < CheckInLimit.PerAddress,
            $"300 reports stating another port had it asked {asked} times");
    }

    // A peer lists an EE server with a report. This mirror asks the server for its own, from the check-in socket, and
    // lists it with what the server says. Before: the peer's copy, its name and Discord link with it.
    private static async Task AServerAPeerListsIsAskedForItsOwnReport()
    {
        var clock = new Clock();
        using var server = new FakeServer("Its own name", "own-invite");
        using var peer = new FakePeer([Peers(server.Endpoint, clock.Now, "Peer's name", "peer-invite")]);
        await using var master = await Master.StartAsync(clock, HintedPort, peer.Url);

        var listed = await WaitForAsync(() =>
            master.Tracker.Snapshot() is [{ Name: "Its own name", Report.DiscordInvite: "own-invite" }]);
        Check(listed,
            $"a server a peer lists isn't listed with its own name and report: {Describe(master.Tracker.Snapshot())}");
        Check(server.Asked("BMRQ") > 0, "a server a peer has a report from wasn't asked for its own");
    }

    // A peer's list past 16 MB (2000 servers at 8 KB) isn't read, and Follow goes on. Before: a 17 MB name was taken
    // in and listed. No master runs here, so nothing else takes what is due.
    private static async Task AMirrorThatSendsTooMuchIsntRead()
    {
        var clock = new Clock();
        var tracker = Tracker(clock);
        using var peer = new FakePeer([Peers(At("203.0.113.10", 5121), clock.Now, new string('a', 17_000_000))]);
        var options = Options.Create(new MasterOptions { Follow = [peer.Url] });
        using var follow = new FollowService(options, tracker, clock, NullLogger<FollowService>.Instance);
        await follow.StartAsync(CancellationToken.None);

        var served = await WaitForAsync(() => peer.Served > 0);
        await Task.Delay(500); // for the merge, if any
        Check(served && tracker.Snapshot().Count == 0 && tracker.TakeDue().Count == 0,
            $"a 17 MB list from a peer was read: {tracker.Snapshot().Count} listed");
        Check(follow.ExecuteTask is { IsFaulted: false }, "Follow stopped after a peer sent too much");
        await follow.StopAsync(CancellationToken.None);
    }

    // xp_serverlist checks a 1.23 server in from a socket of its own and answers the BMRQ there with edition 1.23, its
    // Discord link and its world: the server is listed as 1.23 with both. Before: any report made a server EE.
    private static async Task A123ServersReportKeepsIt123()
    {
        var clock = new Clock();
        using var server = new FakeServer("A 1.23 server", "never-asked");
        await using var master = await Master.StartAsync(clock, LegacyPort);
        using var plugin = Loopback();
        var token = await master.CheckInAsync(plugin, server.Endpoint.Port);
        await plugin.SendAsync(Report(token, server.Endpoint.Port,
            ("edition", "1.23"), ("discord", "https://discord.gg/legacy-invite"), ("world", "Example World")), master.Endpoint);

        await WaitForAsync(() => master.Tracker.Snapshot() is [{ Report: not null }]);
        var listed = master.Tracker.Snapshot() is [var state] ? ServerEndpoints.ToDto(state) : null;
        Check(listed is { Edition: "1.23", DiscordUrl: "https://discord.gg/legacy-invite", World: "Example World" },
            $"a 1.23 server's report: edition {listed?.Edition}, Discord {listed?.DiscordUrl}, world {listed?.World}; "
            + Describe(master.Tracker.Snapshot()));
    }

    private static byte[] Report(byte[] token, int gamePort, params (string Key, string Value)[] pairs) =>
        [.. "BMRP"u8, .. token, .. Word(gamePort), .. pairs.SelectMany(p => Str8(p.Key).Concat(Str8(p.Value)))];

    /// A UDP socket on 127.0.0.1. As on the master's, an ICMP "port unreachable" doesn't fail the next receive.
    private static UdpClient Loopback()
    {
        var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        if (OperatingSystem.IsWindows())
            socket.Client.IOControl(-1744830452, [0, 0, 0, 0], null); // SIO_UDP_CONNRESET off
        return socket;
    }

    /// The next packet with this tag that reaches the socket within the time, or null.
    private static async Task<byte[]?> ReceiveAsync(UdpClient socket, string tag, TimeSpan within)
    {
        using var wait = new CancellationTokenSource(within);
        try
        {
            while (true)
            {
                var packet = (await socket.ReceiveAsync(wait.Token)).Buffer;
                if (Messages.Tag(packet) == tag)
                    return packet;
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    /// How many packets with this tag reach the socket until none has for the time.
    private static async Task<int> CountAsync(UdpClient socket, string tag, TimeSpan within)
    {
        var count = 0;
        while (await ReceiveAsync(socket, tag, within) is not null)
            count++;
        return count;
    }

    private static async Task<bool> WaitForAsync(Func<bool> condition)
    {
        for (var tries = 0; tries < 50 && !condition(); tries++)
            await Task.Delay(100);
        return condition();
    }

    /// A master on 127.0.0.1 with its own tracker and state file, following the peer when there is one.
    private sealed class Master : IAsyncDisposable
    {
        private readonly string _stateFile =
            Path.Combine(Path.GetTempPath(), $"nwn2-master-test-{Guid.NewGuid():N}.json");
        private readonly MasterService _service;
        private readonly FollowService? _follow;

        public ServerTracker Tracker { get; }
        public IPEndPoint Endpoint { get; }

        private Master(Clock clock, int port, string? peer)
        {
            var options = Options.Create(new MasterOptions
            {
                BindAddress = "127.0.0.1",
                Port = port,
                StateFile = _stateFile,
                KnownServersFile = "no-such-folder/known-servers.txt",
                BlockedFile = "no-such-folder/blocked.txt",
                Follow = peer is null ? [] : [peer],
            });
            var alerts = Alerts(clock);
            Tracker = new ServerTracker(clock, alerts, NullLogger<ServerTracker>.Instance);
            Endpoint = new IPEndPoint(IPAddress.Loopback, port);
            var store = new ServerStore(options, NullLogger<ServerStore>.Instance);
            _service = new MasterService(options, Tracker, store, alerts, clock, NullLogger<MasterService>.Instance);
            if (peer is not null)
                _follow = new FollowService(options, Tracker, clock, NullLogger<FollowService>.Instance);
        }

        public static async Task<Master> StartAsync(Clock clock, int port, string? peer = null)
        {
            var master = new Master(clock, port, peer);
            await master._service.StartAsync(CancellationToken.None);
            if (master._follow is not null)
                await master._follow.StartAsync(CancellationToken.None);
            return master;
        }

        /// Checks in from the socket until the master answers, and returns the token of its BMRQ.
        public async Task<byte[]> CheckInAsync(UdpClient sender, int gamePort)
        {
            byte[] checkIn = [.. "BMST"u8, .. Word(gamePort)];
            for (var tries = 0; tries < 25; tries++)
            {
                await sender.SendAsync(checkIn, Endpoint);
                if (await ReceiveAsync(sender, "BMRQ", TimeSpan.FromMilliseconds(200)) is { } request)
                    return request[4..];
            }
            throw new TimeoutException($"the master on {Endpoint} didn't answer a check-in");
        }

        public async ValueTask DisposeAsync()
        {
            if (_follow is not null)
                await _follow.StopAsync(CancellationToken.None);
            await _service.StopAsync(CancellationToken.None);
            _follow?.Dispose();
            _service.Dispose();
            File.Delete(_stateFile);
        }
    }

    /// A game server on 127.0.0.1 that answers the master's queries, and BMRQ as NWN2ServerMod does.
    private sealed class FakeServer : IDisposable
    {
        private readonly UdpClient _socket = Loopback();
        private readonly CancellationTokenSource _stop = new();
        private readonly Dictionary<string, int> _asked = [];
        private readonly string _name;
        private readonly string _invite;

        public FakeServer(string name, string invite)
        {
            (_name, _invite) = (name, invite);
            _ = AnswerAsync();
        }

        public IPEndPoint Endpoint => (IPEndPoint)_socket.Client.LocalEndPoint!;

        public int Asked(string tag)
        {
            lock (_asked)
                return _asked.GetValueOrDefault(tag);
        }

        private async Task AnswerAsync()
        {
            try
            {
                while (true)
                {
                    var request = await _socket.ReceiveAsync(_stop.Token);
                    var tag = Messages.Tag(request.Buffer);
                    lock (_asked)
                        _asked[tag] = _asked.GetValueOrDefault(tag) + 1;
                    if (Reply(tag, request.Buffer) is { } reply)
                        await _socket.SendAsync(reply, request.RemoteEndPoint);
                }
            }
            catch (OperationCanceledException)
            {
                // stopped
            }
        }

        private byte[]? Reply(string tag, byte[] request) => tag switch
        {
            "BNXI" => [.. "BNXR"u8, .. Word(Endpoint.Port), 0xFC, 0, 1, 30, 1, 64, 0, 0, 0, 0, 0, 0, 3,
                .. Str8("Module"), .. Str8("1765")],
            "BNES" => [.. "BNER"u8, (byte)'U', .. Word(Endpoint.Port), 0, .. Str8(_name)],
            "BNDS" => [.. "BNDR"u8, .. Word(Endpoint.Port), .. Str32("About it"), .. Str32("The module"),
                .. Str32("1765"), .. Word(9), .. Str32(""), .. Str32("")],
            "BMRQ" => [.. "BMRP"u8, .. request.AsSpan(4, Messages.TokenLength), .. Word(Endpoint.Port),
                .. Str8("discord"), .. Str8(_invite)],
            _ => null,
        };

        public void Dispose()
        {
            _stop.Cancel();
            _socket.Dispose();
        }
    }

    /// Another mirror's /api/v1/state, served over HTTP on 127.0.0.1 to whoever asks.
    private sealed class FakePeer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly byte[] _response;
        private int _served;

        public FakePeer(List<ServerState> servers)
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(servers, ServerStore.Json);
            var head = "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\n"
                + $"Content-Length: {body.Length}\r\nConnection: close\r\n\r\n";
            _response = [.. Encoding.ASCII.GetBytes(head), .. body];
            _listener.Start();
            _ = ServeAsync();
        }

        public string Url => $"http://{_listener.LocalEndpoint}";

        /// Responses written, or cut off by the reader.
        public int Served => Volatile.Read(ref _served);

        private async Task ServeAsync()
        {
            try
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    await RespondAsync(client.GetStream());
                    Interlocked.Increment(ref _served);
                }
            }
            catch (OperationCanceledException)
            {
                // stopped
            }
        }

        private async Task RespondAsync(NetworkStream stream)
        {
            var request = new StringBuilder();
            var buffer = new byte[1024];
            int read;
            while (!request.ToString().Contains("\r\n\r\n") && (read = await stream.ReadAsync(buffer, _stop.Token)) > 0)
                request.Append(Encoding.ASCII.GetString(buffer, 0, read));
            try
            {
                await stream.WriteAsync(_response, _stop.Token);
            }
            catch (IOException)
            {
                // the reader stopped reading
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
        }
    }
}
