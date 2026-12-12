using System.Text;
using Nwn2MasterServer.Protocol;

namespace Nwn2MasterServer.Tests;

public class MessagesTests
{
    // Replies as a server sends them.
    private static byte[] Info(byte marker = 0xFC) =>
        [.. "BNXR"u8, 0x01, 0x14, marker, 1, 2, 30, 13, 96, 0, 2, 0, 1, 0, 1, 3, .. Str8("example"), .. Str8("1765")];

    private static byte[] Name(string name) => [.. "BNER"u8, (byte)'U', 0x01, 0x14, 0, .. Str8(name)];

    private static byte[] Details(byte[] moduleDescription) =>
    [
        .. "BNDR"u8, 0x01, 0x14, .. Str32("Server text"u8), .. Str32(moduleDescription), .. Str32("1765"u8),
        3, 0, .. Str32("https://example.org"u8), .. Str32(""u8),
    ];

    private static byte[] Str8(string text) => [(byte)text.Length, .. Encoding.Latin1.GetBytes(text)];
    private static byte[] Str32(ReadOnlySpan<byte> text) => [.. BitConverter.GetBytes(text.Length), .. text];

    [Fact]
    public void Parses_info()
    {
        Assert.Equal("BNXR", Messages.Tag(Info()));
        Assert.Equal(new ServerInfo(DataPort: 5121, HasPassword: true, MinLevel: 2, MaxLevel: 30, ActivePlayers: 13,
            MaxPlayers: 96, LocalVault: false, PvpLevel: 2, PlayerPause: false, OnePartyOnly: true, Elc: false,
            Ilr: true, ExpansionsMask: 3, ModuleName: "example", Build: 1765), Messages.ParseInfo(Info()));
    }

    [Fact]
    public void Parses_name() => Assert.Equal("Example Server", Messages.ParseName(Name("Example Server")));

    [Fact]
    public void Parses_details() =>
        Assert.Equal(new ServerDetails("Server text", "Module text", 3, "https://example.org", ""),
            Messages.ParseDetails(Details("Module text"u8.ToArray())));

    [Fact]
    public void Reads_utf8_and_windows_1252_text()
    {
        Assert.Equal("à bientôt", Messages.ParseDetails(Details(Encoding.UTF8.GetBytes("à bientôt")))!.ModuleDescription);
        Assert.Equal("café", Messages.ParseName(Name("café")));
    }

    [Fact]
    public void Rejects_short_packets()
    {
        foreach (var packet in new[] { Info(), Name("Example Server"), Details("Module text"u8.ToArray()) })
        {
            for (var length = 0; length < packet.Length; length++)
            {
                Assert.Null(Messages.ParseInfo(packet[..length]));
                Assert.Null(Messages.ParseName(packet[..length]));
                Assert.Null(Messages.ParseDetails(packet[..length]));
            }
        }
    }

    [Fact]
    public void Rejects_nwn1_info() => Assert.Null(Messages.ParseInfo(Info(marker: 0xFD)));

    [Fact]
    public void Builds_skywings_queries()
    {
        Assert.Equal([.. "BNXI"u8, 0xE9, 0x17], Messages.InfoRequest(6121));
        Assert.Equal([.. "BNES"u8, 0xE9, 0x17, 0], Messages.NameRequest(6121));
        Assert.Equal([.. "BNDS"u8, 0xE9, 0x17], Messages.DetailsRequest(6121));
        Assert.Equal([.. "BMSR"u8, 0x40, 0, 0, 0], Messages.CheckInReply);
    }

    [Fact]
    public void Reads_check_in_port()
    {
        Assert.Equal((ushort)5121, Messages.ParseCheckIn([.. "BMST"u8, 0x01, 0x14]));
        Assert.Null(Messages.ParseCheckIn([.. "BMST"u8, 0x01]));
    }
}
