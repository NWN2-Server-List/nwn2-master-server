using Nwn2MasterServer.Protocol;

namespace Nwn2MasterServer.Tests;

public class GameTextTests
{
    [Fact]
    public void Reads_utf8() =>
        Assert.Equal("à bientôt", GameText.Decode([0xC3, 0xA0, .. " bient"u8, 0xC3, 0xB4, (byte)'t']));

    [Fact]
    public void Reads_windows_1252_when_not_utf8() =>
        Assert.Equal("café’s", GameText.Decode([.. "caf"u8, 0xE9, 0x92, (byte)'s']));

    [Fact]
    public void Reads_empty() => Assert.Equal("", GameText.Decode([]));
}
