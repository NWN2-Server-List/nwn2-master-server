// The master and server-query messages. Layouts follow Skywing's NWMasterServer.cs (see NOTICE).

using System.Text;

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

public static class Messages
{
    /// The reply to a check-in: BMSR + MST_STATUS_ONLINE.
    public static readonly byte[] CheckInReply = [.. "BMSR"u8, 0x40, 0, 0, 0];

    public static string Tag(ReadOnlySpan<byte> packet) =>
        packet.Length < 4 ? "" : Encoding.ASCII.GetString(packet[..4]);

    // Each query carries the master's port.
    public static byte[] InfoRequest(ushort masterPort) => [.. "BNXI"u8, (byte)masterPort, (byte)(masterPort >> 8)];
    public static byte[] NameRequest(ushort masterPort) => [.. "BNES"u8, (byte)masterPort, (byte)(masterPort >> 8), 0];
    public static byte[] DetailsRequest(ushort masterPort) => [.. "BNDS"u8, (byte)masterPort, (byte)(masterPort >> 8)];

    /// BMST: the port the server plays on.
    public static ushort? ParseCheckIn(ReadOnlySpan<byte> packet)
    {
        var r = new PacketReader(packet);
        var port = r.UInt16();
        return r.Ok ? port : null;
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
