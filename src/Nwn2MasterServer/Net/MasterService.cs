// The master's two UDP sockets. As in Skywing's NWMasterServer.cs (see NOTICE), queries go out
// from a second socket, so a server is listed only if it answers an address it never contacted,
// the way it has to for players.

using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Options;
using Nwn2MasterServer.Protocol;
using Nwn2MasterServer.Tracking;

namespace Nwn2MasterServer.Net;

public sealed class MasterService(IOptions<MasterOptions> options, ServerTracker tracker, ServerStore store,
    TimeProvider time, ILogger<MasterService> log) : BackgroundService
{
    private const int SaveEverySeconds = 60;
    private const int RefreshListsEverySeconds = 600;

    private readonly MasterOptions _options = options.Value;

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
                PollAsync(query, stop));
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
        if (Messages.Tag(packet) == "BMST" && Messages.ParseCheckIn(packet) is { } dataPort)
        {
            log.LogDebug("Check-in from {Sender} for port {Port}", sender, dataPort);
            Send(master, Messages.CheckInReply, sender);
            tracker.OnCheckIn(sender, dataPort);
        }
        else
        {
            log.LogDebug("Ignored {Tag} from {Sender}", Messages.Tag(packet), sender);
        }
    }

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

    private async Task PollAsync(Socket query, CancellationToken stop)
    {
        var port = (ushort)_options.Port;
        byte[] info = Messages.InfoRequest(port), name = Messages.NameRequest(port), details = Messages.DetailsRequest(port);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), time);
        for (var second = 1; await timer.WaitForNextTickAsync(stop); second++)
        {
            foreach (var (server, listed) in tracker.TakeDue())
            {
                // Name and details only once it has answered, so a forged check-in costs one small packet.
                Send(query, info, server);
                if (listed)
                {
                    Send(query, name, server);
                    Send(query, details, server);
                }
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
    private async Task RefreshListsAsync(CancellationToken stop)
    {
        var errors = new List<string>();
        tracker.SetBlocked(ServerLists.ParseBlocked(await ReadAsync(_options.BlockedFile, errors, stop), errors));
        var known = ServerLists.ParseKnown(await ReadAsync(_options.KnownServersFile, errors, stop), errors);
        tracker.SetKnown(await ServerLists.ResolveAsync(known, errors, stop));

        foreach (var error in errors)
            log.LogWarning("Server lists: {Error}", error);
    }

    private static async Task<string[]> ReadAsync(string file, List<string> errors, CancellationToken stop)
    {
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
}
