using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Nwn2MasterServer.Protocol;
using Nwn2MasterServer.Tracking;

namespace Nwn2MasterServer.Tests;

/// A clock the test moves by hand.
public sealed class ManualTime : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
    public void Advance(double seconds) => Now += TimeSpan.FromSeconds(seconds);
}

public class ServerTrackerTests
{
    private static readonly IPEndPoint Server = IPEndPoint.Parse("203.0.113.10:5121");
    private static readonly IPEndPoint Outside = IPEndPoint.Parse("203.0.113.10:61000");

    private readonly ManualTime _time = new();
    private readonly ServerTracker _tracker;

    public ServerTrackerTests() => _tracker = new ServerTracker(_time, NullLogger<ServerTracker>.Instance);

    private static ServerInfo Info(ushort port = 5121, byte players = 4, string module = "Module") =>
        new(port, false, 1, 30, players, 60, false, 2, false, false, true, true, 3, module, 1765);

    private void Known(params string[] endpoints) =>
        _tracker.SetKnown(endpoints.ToDictionary(IPEndPoint.Parse, e => e));

    private List<IPEndPoint> Due() => _tracker.TakeDue().Select(d => d.Endpoint).ToList();

    [Fact]
    public void Listed_once_it_answers_the_info_query()
    {
        _tracker.SetKnown(new() { [Server] = "pw.example:5121" });
        _tracker.OnName(Server, "A Server");
        Assert.Empty(_tracker.Snapshot());

        _tracker.OnInfo(Server, Info());

        var listed = Assert.Single(_tracker.Snapshot());
        Assert.True(listed.Online);
        Assert.Equal(("A Server", "pw.example:5121"), (listed.Name, listed.Address));
    }

    [Fact]
    public void Ignores_replies_from_servers_it_never_queried()
    {
        _tracker.OnInfo(Server, Info());

        Assert.Empty(_tracker.Snapshot());
    }

    [Fact]
    public void Offline_five_minutes_after_the_last_reply()
    {
        Known("203.0.113.10:5121");
        _tracker.OnInfo(Server, Info());

        _time.Advance(299);
        _tracker.TakeDue();
        Assert.True(_tracker.Snapshot()[0].Online);

        _time.Advance(1);
        _tracker.TakeDue();
        Assert.False(_tracker.Snapshot()[0].Online);

        _tracker.OnInfo(Server, Info());
        Assert.True(_tracker.Snapshot()[0].Online);
    }

    [Fact]
    public void Asks_only_for_info_until_a_server_answers()
    {
        Known("203.0.113.10:5121");
        Assert.Equal([(Server, false)], _tracker.TakeDue());

        _tracker.OnInfo(Server, Info());
        Assert.Equal([(Server, true)], _tracker.TakeDue());
    }

    [Fact]
    public void Polls_known_servers_every_five_minutes_offline_and_15_to_45_seconds_online()
    {
        Known("203.0.113.10:5121");
        Assert.Equal([Server], Due());

        _time.Advance(299);
        Assert.Empty(Due());
        _time.Advance(1);
        Assert.Equal([Server], Due());

        _tracker.OnInfo(Server, Info());
        Assert.Equal([Server], Due());
        _time.Advance(14);
        Assert.Empty(Due());
        _time.Advance(31);
        Assert.Equal([Server], Due());
    }

    [Fact]
    public void A_check_in_gets_one_try_and_is_dropped_if_it_never_answers()
    {
        _tracker.OnCheckIn(Server, 5121);
        Assert.Equal([Server], Due());

        _time.Advance(60);
        _tracker.OnCheckIn(Server, 5121);
        Assert.Empty(Due());

        _time.Advance(60);
        _tracker.TakeDue();
        _tracker.OnInfo(Server, Info());
        Assert.Empty(_tracker.Snapshot());
    }

    [Fact]
    public void A_check_in_from_another_port_tries_both_ports()
    {
        _tracker.OnCheckIn(Outside, 5121);

        Assert.Equal([Server, Outside], Due());
    }

    [Fact]
    public void A_check_in_from_an_offline_server_polls_it_at_once()
    {
        _tracker.OnCheckIn(Server, 5121);
        _tracker.OnInfo(Server, Info());
        _time.Advance(300);
        Assert.Equal([Server], Due()); // now offline; next retry is in an hour

        _time.Advance(60);
        Assert.Empty(Due());
        _tracker.OnCheckIn(Server, 5121);
        Assert.Equal([Server], Due());
    }

    [Fact]
    public void Forgets_a_server_gone_seven_days_unless_its_known()
    {
        var known = IPEndPoint.Parse("203.0.113.11:5121");
        Known("203.0.113.11:5121");
        _tracker.OnCheckIn(Server, 5121);
        _tracker.OnInfo(Server, Info());
        _tracker.OnInfo(known, Info());

        _time.Advance(TimeSpan.FromDays(7).TotalSeconds);
        _tracker.TakeDue();

        Assert.Equal(known, Assert.Single(_tracker.Snapshot()).Endpoint);
    }

    [Fact]
    public void Drops_a_nat_duplicate_for_the_port_the_server_reports()
    {
        _tracker.OnCheckIn(Outside, 5121);
        _tracker.OnInfo(Server, Info());

        _tracker.OnInfo(Outside, Info(port: 5121));

        Assert.Equal(Server, Assert.Single(_tracker.Snapshot()).Endpoint);
    }

    [Fact]
    public void Keeps_two_servers_on_one_address()
    {
        Known("203.0.113.10:5121", "203.0.113.10:5122");

        _tracker.OnInfo(Server, Info(5121, module: "Main"));
        _tracker.OnInfo(IPEndPoint.Parse("203.0.113.10:5122"), Info(5122, module: "Builder"));

        Assert.Equal(2, _tracker.Snapshot().Count);
    }

    [Fact]
    public void Drops_and_ignores_blocked_servers()
    {
        Known("203.0.113.10:5121");
        _tracker.OnInfo(Server, Info());

        _tracker.SetBlocked(["203.0.113.10"]);
        _tracker.OnCheckIn(Server, 5121);
        _tracker.OnInfo(Server, Info());

        Assert.Empty(_tracker.Snapshot());
    }

    [Fact]
    public void Loaded_servers_are_online_only_if_seen_recently()
    {
        var recent = new ServerState { Endpoint = Server, Info = Info(), LastSeen = _time.Now.AddMinutes(-2) };
        var old = recent with { Endpoint = IPEndPoint.Parse("203.0.113.11:5121"), LastSeen = _time.Now.AddHours(-1) };

        _tracker.Load([recent, old]);

        var online = _tracker.Snapshot().ToDictionary(s => s.Endpoint, s => s.Online);
        Assert.True(online[recent.Endpoint]);
        Assert.False(online[old.Endpoint]);
    }
}
