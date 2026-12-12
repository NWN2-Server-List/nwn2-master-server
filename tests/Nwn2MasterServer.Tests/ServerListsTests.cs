using System.Net;
using Nwn2MasterServer.Tracking;

namespace Nwn2MasterServer.Tests;

public class ServerListsTests
{
    [Fact]
    public void Known_list_skips_comments_blanks_and_duplicates()
    {
        var errors = new List<string>();
        var known = ServerLists.ParseKnown(
            ["# comment", "", "play.example.org:5121   # main", "PLAY.EXAMPLE.ORG:5121", "203.0.113.7:5122"], errors);

        Assert.Empty(errors);
        Assert.Equal([("play.example.org", (ushort)5121), ("203.0.113.7", (ushort)5122)], known);
    }

    [Theory]
    [InlineData("no-port.example")]
    [InlineData("host:notaport")]
    [InlineData("host:0")]
    [InlineData(":5121")]
    public void Known_list_reports_bad_lines(string line)
    {
        var errors = new List<string>();

        Assert.Empty(ServerLists.ParseKnown([line], errors));
        Assert.Single(errors);
    }

    [Fact]
    public void Blocked_list_takes_addresses_and_endpoints()
    {
        var errors = new List<string>();
        var blocked = ServerLists.ParseBlocked(
            ["203.0.113.5          # whole address", "198.51.100.7:5122    # one server", "nonsense"], errors);

        Assert.Equal(["203.0.113.5", "198.51.100.7:5122"], blocked);
        Assert.Single(errors);
    }

    [Fact]
    public async Task Resolves_addresses_and_reports_failures()
    {
        var errors = new List<string>();
        var resolved = await ServerLists.ResolveAsync([("203.0.113.9", 5121), ("no-such-host.invalid", 5121)], errors, default);

        Assert.Equal("203.0.113.9:5121", Assert.Single(resolved).Value);
        Assert.Equal(IPEndPoint.Parse("203.0.113.9:5121"), resolved.Keys.Single());
        Assert.Single(errors);
    }
}
