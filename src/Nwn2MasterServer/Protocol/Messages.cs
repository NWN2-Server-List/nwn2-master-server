// The master and server-query messages. Layouts follow Skywing's NWMasterServer.cs (see NOTICE).

using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace Nwn2MasterServer.Protocol;

/// BNXR: settings and player count.
public sealed record ServerInfo(
    ushort DataPort,
    bool HasPassword,
    byte MinLevel,
    byte MaxLevel,
    byte ActivePlayers,
    byte MaxPlayers,
    bool LocalVault,
    byte PvpLevel,
    bool PlayerPause,
    bool OnePartyOnly,
    bool Elc,
    bool Ilr,
    byte ExpansionsMask,
    string ModuleName,
    ushort Build);

/// BNDR: descriptions, game type and links.
public sealed record ServerDetails(
    string ServerDescription,
    string ModuleDescription,
    ushort GameType,
    string ModuleUrl,
    string PwcUrl);

/// BMRP: what a server reports about itself. NWN2ServerMod's makes it EE; xp_serverlist's, on a 1.23 server, states
/// edition 1.23.
public sealed record ServerReport(string DiscordInvite, string World = "", string Edition = "", string InstanceId = "")
{
    /// The only edition a report states (xp_serverlist's); one without it is EE.
    public const string Edition123 = "1.23";
}

public static class Messages
{
    public const int TokenLength = 8;

    // An invite code, bare or as a discord.gg or discord.com/invite link.
    private static readonly Regex Invite = new(
        @"^(?:(?:https?://)?(?:www\.)?(?:discord\.gg|discord(?:app)?\.com/invite)/)?([A-Za-z0-9-]{2,32})/?$");

    // What names one server of a world wherever it moves: letters, digits and - _ . : (a GUID without braces fits).
    private static readonly Regex InstanceIdText = new(@"^[A-Za-z0-9._:-]{1,64}\z");

    /// The reply to a check-in: BMSR + MST_STATUS_ONLINE.
    public static readonly byte[] CheckInReply = [.. "BMSR"u8, 0x40, 0, 0, 0];

    public static string Tag(ReadOnlySpan<byte> packet) =>
        packet.Length < 4 ? "" : Encoding.ASCII.GetString(packet[..4]);

    // Each query carries the master's port.
    public static byte[] InfoRequest(ushort masterPort) => [.. "BNXI"u8, (byte)masterPort, (byte)(masterPort >> 8)];
    public static byte[] NameRequest(ushort masterPort) => [.. "BNES"u8, (byte)masterPort, (byte)(masterPort >> 8), 0];
    public static byte[] DetailsRequest(ushort masterPort) => [.. "BNDS"u8, (byte)masterPort, (byte)(masterPort >> 8)];

    /// BMRQ: asks whoever checked in for its report. The token has to come back from the same address.
    public static byte[] ReportRequest(ReadOnlySpan<byte> token) => [.. "BMRQ"u8, .. token];

    /// BMST: the port the server plays on.
    public static ushort? ParseCheckIn(ReadOnlySpan<byte> packet)
    {
        var r = new PacketReader(packet);
        var port = r.UInt16();
        return r.Ok ? port : null;
    }

    /// BMRP: the token, the game port, then key and value strings to the end. Unknown keys are skipped.
    /// Address is where the server says players reach it, as an IPv4 address and port.
    public static (byte[] Token, ushort DataPort, ServerReport Report, IPEndPoint? Address)? ParseReport(
        ReadOnlySpan<byte> packet)
    {
        var r = new PacketReader(packet);
        var token = r.Bytes(TokenLength).ToArray();
        var port = r.UInt16();
        var report = new ServerReport("");
        IPEndPoint? address = null;
        while (r.More)
        {
            var (key, value) = (r.Str8(), r.Str8());
            if (key == "discord")
                report = report with { DiscordInvite = Invite.Match(value.Trim()).Groups[1].Value };
            else if (key == "world")
                report = report with { World = GameText.World(value) };
            else if (key == "edition")
                report = report with { Edition = value.Trim() == ServerReport.Edition123 ? ServerReport.Edition123 : "" };
            else if (key == "instance_id")
                report = report with { InstanceId = InstanceIdText.IsMatch(value.Trim()) ? value.Trim() : "" };
            else if (key == "address" && IPEndPoint.TryParse(value.Trim(), out var stated)
                && stated is { AddressFamily: AddressFamily.InterNetwork, Port: not 0 })
                address = stated;
        }
        return r.Ok ? (token, port, report, address) : null;
    }

    public static ServerInfo? ParseInfo(ReadOnlySpan<byte> packet)
    {
        var r = new PacketReader(packet);
        var port = r.UInt16();
        var isNwn2 = r.Byte() == 0xFC; // NWN1 sends 0xFD
        var info = new ServerInfo(port, r.Byte() != 0, r.Byte(), r.Byte(), r.Byte(), r.Byte(), r.Byte() != 0,
            r.Byte(), r.Byte() != 0, r.Byte() != 0, r.Byte() != 0, r.Byte() != 0, r.Byte(), r.Str8(), Build(r.Str8()));
        return r.Ok && isNwn2 ? info : null;
    }

    /// BNER: the server's name.
    public static string? ParseName(ReadOnlySpan<byte> packet)
    {
        var r = new PacketReader(packet);
        var valid = r.Byte() == 'U';
        r.UInt16(); // data port
        valid &= r.Byte() == 0;
        var name = r.Str8();
        return r.Ok && valid ? name : null;
    }

    public static ServerDetails? ParseDetails(ReadOnlySpan<byte> packet)
    {
        var r = new PacketReader(packet);
        r.UInt16(); // data port
        var serverDescription = r.Str32();
        var moduleDescription = r.Str32();
        r.Str32(); // build, also in BNXR
        var details = new ServerDetails(serverDescription, moduleDescription, r.UInt16(), r.Str32(), r.Str32());
        return r.Ok ? details : null;
    }

    private static ushort Build(string text) => ushort.TryParse(text, out var build) ? build : (ushort)0;
}
