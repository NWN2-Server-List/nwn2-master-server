// The master's two UDP sockets. As in Skywing's NWMasterServer.cs (see NOTICE), queries go out
// from a second socket, so a server is listed only if it answers an address it never contacted,
// the way it has to for players.

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Nwn2MasterServer.Protocol;
using Nwn2MasterServer.Tracking;

namespace Nwn2MasterServer.Net;

public sealed class MasterService(IOptions<MasterOptions> options, ServerTracker tracker, ServerStore store,
    AlertService alerts, TimeProvider time, ILogger<MasterService> log) : BackgroundService
{
    private const int SaveEverySeconds = 60;
    private const int RefreshListsEverySeconds = 600;

    private readonly MasterOptions _options = options.Value;
    private readonly byte[] _tokenKey = RandomNumberGenerator.GetBytes(32);
    private readonly CheckInLimit _checkIns = new(time);
    private readonly CheckInLimit _stated = new(time); // reports stating an address, by the address stated
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly Dictionary<string, string[]> _fetched = []; // each list's last copy from ListsUrl
    private IPAddress? _publicAddress;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        tracker.Load(store.Load());
        await RefreshListsAsync(stop);

        var bind = IPAddress.Parse(_options.BindAddress);
        using var master = Open(new IPEndPoint(bind, _options.Port));
        using var query = Open(new IPEndPoint(bind, 0));
        log.LogInformation("Check-ins on UDP {Master}; queries from UDP {Query}", master.LocalEndPoint, query.LocalEndPoint);

        try
        {
            await Task.WhenAll(
                ReceiveAsync(master, (packet, sender) => OnMasterPacket(master, packet, sender), stop),
                ReceiveAsync(query, OnQueryReply, stop),
                PollAsync(master, query, stop));
        }
        finally
        {
            store.Save(tracker.Snapshot());
        }
    }

    private static Socket Open(IPEndPoint endpoint)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        if (OperatingSystem.IsWindows())
        {
            // SIO_UDP_CONNRESET off: an ICMP "port unreachable" from one server must not fail the next receive.
            socket.IOControl(-1744830452, [0, 0, 0, 0], null);
        }
        socket.Bind(endpoint);
        return socket;
    }

    private async Task ReceiveAsync(Socket socket, Action<byte[], IPEndPoint> handle, CancellationToken stop)
    {
        var buffer = new byte[65535]; // the largest datagram; descriptions run to several KB
        var anyone = new IPEndPoint(IPAddress.Any, 0);
        while (true)
        {
            try
            {
                var received = await socket.ReceiveFromAsync(buffer, SocketFlags.None, anyone, stop);
                handle(buffer[..received.ReceivedBytes], (IPEndPoint)received.RemoteEndPoint);
            }
            catch (SocketException e)
            {
                log.LogDebug("Receive on {Socket}: {Error}", socket.LocalEndPoint, e.SocketErrorCode);
            }
        }
    }

    private void OnMasterPacket(Socket master, byte[] packet, IPEndPoint sender)
    {
        // 1.23 servers also send BMHB, BMSU, BMMO and BMDC here, and the BMAU/BMPA login checks,
        // which Skywing's master approves. None of those are answered yet.
        // Replies and the token use the real sender; the list uses the address players reach.
        var from = ListedFrom(sender, _publicAddress);
        switch (Messages.Tag(packet))
        {
            case "BMST" when Messages.ParseCheckIn(packet) is { } dataPort:
                if (!MayCheckIn(sender.Address))
                    break;
                log.LogDebug("Check-in from {Sender} for port {Port}, listed at {Address}", sender, dataPort, from.Address);
                Send(master, Messages.CheckInReply, sender);
                Send(master, Messages.ReportRequest(Token(sender, 0)), sender); // only NWN2ServerMod answers
                tracker.OnCheckIn(from, dataPort);
                break;
            case "BMRP" when Messages.ParseReport(packet) is { } report && IsToken(report.Token, sender):
                if (report.Address is { } stated && !stated.Equals(sender))
                {
                    // The server says players reach it somewhere else. Anyone could say that, so
                    // nothing is kept from this report: that address is asked for its own. That
                    // counts as a check-in, for the sender and for the address it states.
                    if (MayState(stated.Address, sender.Address) && MayCheckIn(sender.Address)
                        && MayAsk(stated.Address))
                    {
                        log.LogDebug("Report from {Sender} states {Address}; asking there", sender, stated);
                        tracker.OnCheckIn(stated, (ushort)stated.Port);
                        Send(master, Messages.ReportRequest(Token(stated, 0)), stated);
                    }
                    break;
                }

                var server = report.Address ?? new IPEndPoint(from.Address, report.DataPort);
                log.LogDebug("Report from {Sender}, listed at {Server}", sender, server);
                tracker.OnReport(server, report.Report);
                break;
            default:
                log.LogDebug("Ignored {Tag} from {Sender}", Messages.Tag(packet), sender);
                break;
        }
    }

    /// Drops check-ins over the limit, and says so the first time in a minute.
    private bool MayCheckIn(IPAddress sender)
    {
        var verdict = _checkIns.Take(sender);
        if (verdict == CheckInLimit.Verdict.Flood)
            alerts.Post($"Check-ins from {sender} went over {CheckInLimit.PerAddress} a minute; the rest this minute are dropped.");
        else if (verdict == CheckInLimit.Verdict.Full)
            alerts.Post($"Check-ins came from {CheckInLimit.MaxAddresses} addresses this minute; new ones are dropped until the next.");
        return verdict == CheckInLimit.Verdict.Allowed;
    }

    /// A stated address is asked as if it had checked in, so as often. It is counted apart from its own check-ins, so
    /// reports stating it can't use those up.
    private bool MayAsk(IPAddress stated)
    {
        var verdict = _stated.Take(stated);
        if (verdict == CheckInLimit.Verdict.Flood)
            alerts.Post($"Reports stated {stated} more than {CheckInLimit.PerAddress} times a minute; the rest this minute are dropped.");
        else if (verdict == CheckInLimit.Verdict.Full)
            alerts.Post($"Reports stated {CheckInLimit.MaxAddresses} addresses this minute; new ones are dropped until the next.");
        return verdict == CheckInLimit.Verdict.Allowed;
    }

    /// A check-in from a private address is a game server on the master's own network, which the
    /// internet reaches at the master's public address.
    public static IPEndPoint ListedFrom(IPEndPoint sender, IPAddress? publicAddress) =>
        publicAddress is not null && IsPrivate(sender.Address) ? new IPEndPoint(publicAddress, sender.Port) : sender;

    public static bool IsPrivate(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return IPAddress.IsLoopback(address) || b[0] == 10 || (b[0] == 172 && (b[1] & 0xF0) == 16)
            || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    /// An address on a private network may only be stated from one, so the master can't be sent
    /// knocking on its own network.
    public static bool MayState(IPAddress stated, IPAddress sender) =>
        stated.GetAddressBytes()[0] is > 0 and < 224 && (!IsPrivate(stated) || IsPrivate(sender));

    // A check-in's sender can be forged, so a report counts only with the token sent back to that
    // address. A token is good for the minute it was made in and the next.
    private byte[] Token(IPEndPoint sender, int minutesAgo)
    {
        var minute = time.GetUtcNow().ToUnixTimeSeconds() / 60 - minutesAgo;
        return HMACSHA256.HashData(_tokenKey, Encoding.ASCII.GetBytes($"{sender} {minute}"))[..Messages.TokenLength];
    }

    private bool IsToken(byte[] token, IPEndPoint sender) =>
        CryptographicOperations.FixedTimeEquals(token, Token(sender, 0))
        || CryptographicOperations.FixedTimeEquals(token, Token(sender, 1));

    private void OnQueryReply(byte[] packet, IPEndPoint sender)
    {
        switch (Messages.Tag(packet))
        {
            case "BNXR" when Messages.ParseInfo(packet) is { } info:
                tracker.OnInfo(sender, info);
                break;
            case "BNER" when Messages.ParseName(packet) is { } name:
                tracker.OnName(sender, name);
                break;
            case "BNDR" when Messages.ParseDetails(packet) is { } details:
                tracker.OnDetails(sender, details);
                break;
        }
    }

    private async Task PollAsync(Socket master, Socket query, CancellationToken stop)
    {
        var port = (ushort)_options.Port;
        byte[] info = Messages.InfoRequest(port), name = Messages.NameRequest(port), details = Messages.DetailsRequest(port);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), time);
        for (var second = 1; await timer.WaitForNextTickAsync(stop); second++)
        {
            foreach (var (server, listed, askReport) in tracker.TakeDue())
            {
                // Name and details only once it has answered, so a forged check-in costs one small packet.
                Send(query, info, server);
                if (listed)
                {
                    Send(query, name, server);
                    Send(query, details, server);
                }

                // Another mirror has a report from it and this one doesn't. Reports come in on the check-in socket.
                if (askReport)
                    Send(master, Messages.ReportRequest(Token(server, 0)), server);
            }

            if (second % SaveEverySeconds == 0)
                store.Save(tracker.Snapshot());
            if (second % RefreshListsEverySeconds == 0)
                await RefreshListsAsync(stop);
        }
    }

    private void Send(Socket socket, byte[] packet, IPEndPoint to)
    {
        try
        {
            socket.SendTo(packet, to);
        }
        catch (SocketException e)
        {
            log.LogDebug("Send to {Server}: {Error}", to, e.SocketErrorCode);
        }
    }

    /// Re-reads both lists and re-resolves hostnames, so a server whose IP changes is followed.
    /// The public address is resolved the same way; if that fails the last one is kept.
    private async Task RefreshListsAsync(CancellationToken stop)
    {
        var errors = new List<string>();
        tracker.SetBlocked(ServerLists.ParseBlocked(await ReadAsync(_options.BlockedFile, errors, stop), errors));
        var known = ServerLists.ParseKnown(await ReadAsync(_options.KnownServersFile, errors, stop), errors);
        tracker.SetKnown(await ServerLists.ResolveAsync(known, errors, stop));

        if (_options.PublicAddress.Length > 0)
        {
            var own = await ServerLists.ResolveAsync([(_options.PublicAddress, (ushort)0, "")], errors, stop);
            var resolved = own.Keys.FirstOrDefault()?.Address;
            if (resolved is not null && IsPrivate(resolved))
            {
                // A local DNS can answer the name with an inside address, which is no use here.
                errors.Add($"PublicAddress {_options.PublicAddress} is a private address ({resolved}); ignored");
            }
            else if (resolved is not null && !resolved.Equals(_publicAddress))
            {
                log.LogInformation("Check-ins from private addresses are listed under {Address}", resolved);
                _publicAddress = resolved;
            }
        }

        foreach (var error in errors)
            log.LogWarning("Server lists: {Error}", error);
    }

    /// A list from ListsUrl when that's set, else the file here.
    private async Task<string[]> ReadAsync(string file, List<string> errors, CancellationToken stop)
    {
        if (_options.ListsUrl.Length > 0 && await FetchAsync(file, errors, stop) is { } fetched)
            return fetched;
        try
        {
            return await File.ReadAllLinesAsync(MasterOptions.Resolve(file), stop);
        }
        catch (IOException e)
        {
            errors.Add(e.Message);
            return [];
        }
    }

    /// While ListsUrl can't be reached, the last copy it gave is kept, so a blocked server stays
    /// blocked. Null before the first copy.
    private async Task<string[]?> FetchAsync(string file, List<string> errors, CancellationToken stop)
    {
        var url = _options.ListsUrl.TrimEnd('/') + "/" + Path.GetFileName(file);
        try
        {
            return _fetched[file] = (await _http.GetStringAsync(url, stop)).Split('\n');
        }
        catch (Exception e) when (e is HttpRequestException or FormatException or InvalidOperationException
            || (e is OperationCanceledException && !stop.IsCancellationRequested))
        {
            errors.Add($"{url}: {e.Message}");
            return _fetched.GetValueOrDefault(file);
        }
    }
}
