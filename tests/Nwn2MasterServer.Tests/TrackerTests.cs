// ServerTracker in-process, on a clock the tests set. No sockets: the addresses are only data. 192.0.2.0/24,
// 198.51.100.0/24 and 203.0.113.0/24 are documentation ranges.

using System.Net;
using Nwn2MasterServer.Protocol;
using Nwn2MasterServer.Tracking;
using static Nwn2MasterServer.Tests.Checks;
using static Nwn2MasterServer.Tests.Fakes;

namespace Nwn2MasterServer.Tests;

public static class TrackerTests
{
    public static void Run()
    {
        APeersServerIsListedOnlyOnceItAnswersHere();
        APeerNeverReplacesWhatThisMirrorHeard();
        APeerCantKeepAServerOnlineHere();
        APeersMadeUpListIsAskedAFewAtATime();
        APeerNamesNoPrivateOrIPv6Addresses();
        AFloodFromAPeerIsAlertedOnce();
        APeersReportIsNotCopied();
        ServersThatNeverReportHereDontKeepOutAPeersNewOne();
        AServerIsAskedForItsReportEvery5Minutes();
        WaitingCheckInsGiveWayToANewServer();
        AnAddressListsAtMost64();
        DistinctNatMappedServersStayListed();
        DuplicateNatResponsesAreCountedOnce();
        AServerThatMovesPortTakesItsOldPortsPlace();
        WaitingCheckInsOnAnAddressGiveWayToItsServer();
        ARangeInTheBlockedListIsBlocked();
    }

    // A server only another mirror lists is asked here, as a check-in is, and listed once it answers this mirror.
    private static void APeersServerIsListedOnlyOnceItAnswersHere()
    {
        var clock = new Clock();
        var t = Tracker(clock);
        var server = At("203.0.113.10", 5121);

        t.Merge([Peers(server, clock.Now, "Peer's name")], "peer");
        Check(t.Snapshot().Count == 0, $"a peer's server is listed before it answers here: {Describe(t.Snapshot())}");
        Check(t.TakeDue().Any(d => d.Endpoint.Equals(server)), "a peer's server isn't asked here");

        t.OnInfo(server, Info(5121));
        t.OnName(server, "Its own name");
        Check(t.Snapshot() is [{ Name: "Its own name", Online: true }],
            $"a peer's server that answered here isn't listed with what it said: {Describe(t.Snapshot())}");
    }

    // A peer's copy, however recent, doesn't replace what this mirror heard from the server itself.
    private static void APeerNeverReplacesWhatThisMirrorHeard()
    {
        var clock = new Clock();
        var t = Tracker(clock);
        var server = At("203.0.113.10", 5121);
        t.OnCheckIn(server, 5121);
        t.TakeDue();
        t.OnInfo(server, Info(5121));
        t.OnName(server, "Real G");

        clock.Now += TimeSpan.FromSeconds(10); // the peer heard from it after this mirror did
        t.Merge([Peers(server, clock.Now, "Hijacked G", "scam-invite")], "peer");
        Check(t.Snapshot() is [{ Name: "Real G", Report: null }],
            $"a peer's later copy replaced this mirror's: {Describe(t.Snapshot())}");
    }

    // Every mirror polls what it lists, and only answers to this mirror keep a server online here.
    private static void APeerCantKeepAServerOnlineHere()
    {
        var clock = new Clock();
        var t = Tracker(clock);
        var server = At("203.0.113.10", 5121);
        t.OnCheckIn(server, 5121);
        t.TakeDue();
        t.OnInfo(server, Info(5121)); // then it stops answering here

        var polls = 0;
        for (var merge = 0; merge < 12; merge++) // 6 minutes of merges, the peer hearing from it each time
        {
            clock.Now += TimeSpan.FromSeconds(30);
            t.Merge([Peers(server, clock.Now, "G")], "peer");
            polls += t.TakeDue().Count(d => d.Endpoint.Equals(server));
        }
        Check(polls > 0, "a server another mirror hears from isn't polled here");
        Check(t.Snapshot() is [{ Online: false }],
            $"a server silent here for 6 minutes is online because a peer hears from it: {Describe(t.Snapshot())}");
    }

    // 2000 made-up servers from a peer: 15 asked a merge (as many a minute as one address may check in), none listed.
    private static void APeersMadeUpListIsAskedAFewAtATime()
    {
        var clock = new Clock();
        var t = Tracker(clock);
        List<ServerState> MadeUp() => Enumerable.Range(0, 2000)
            .Select(n => Peers(Bench(n / 16, 5121 + n % 16), clock.Now, $"Injected {n}")).ToList();

        var asked = new List<int>();
        for (var merge = 0; merge < 10; merge++)
        {
            t.Merge(MadeUp(), "peer");
            asked.Add(t.TakeDue().Count);
            clock.Now += TimeSpan.FromSeconds(30);
        }
        Check(asked.All(n => n == 15), $"merges of 2000 made-up servers asked {string.Join(", ", asked)}, not 15 each");
        Check(t.Snapshot().Count == 0, $"a peer's made-up servers are listed: {t.Snapshot().Count}");
    }

    // IPv4 only, as check-ins are, and a private address only from a peer on a private network, as a report may state
    // one (MayState), so a peer can't have this mirror knock on its own network.
    private static void APeerNamesNoPrivateOrIPv6Addresses()
    {
        var clock = new Clock();
        var t = Tracker(clock);
        IPEndPoint[] named =
        [
            At("10.0.0.5", 5121), At("192.168.1.1", 5121), At("127.0.0.1", 6121), At("169.254.169.254", 80),
            At("224.0.0.1", 5121), At("0.1.2.3", 5121), At("::1", 5121), At("2001:db8::1", 5121),
            At("203.0.113.10", 5121),
        ];
        t.Merge(named.Select(s => Peers(s, clock.Now, "Named")), "https://list.example.org");
        var asked = t.TakeDue().Select(d => d.Endpoint.ToString()).ToList();
        Check(asked is ["203.0.113.10:5121"], $"a peer had these asked: {string.Join(", ", asked)}");

        t.Merge([Peers(At("10.0.0.5", 5121), clock.Now, "On its network")], "http://127.0.0.1:5080");
        Check(t.TakeDue().Any(d => d.Endpoint.Equals(At("10.0.0.5", 5121))),
            "a peer on this machine can't name a server on its network");
    }

    // The live lists held 21 servers (2026-12-13), so a list with more than 100 new here is a flood: one alert, and
    // another only after a list without one.
    private static void AFloodFromAPeerIsAlertedOnce()
    {
        var clock = new Clock();
        var alerts = Alerts(clock, "http://127.0.0.1:9/not-sent"); // the service isn't started, so nothing is sent
        var t = Tracker(clock, alerts);
        var madeUp = Enumerable.Range(0, 2000)
            .Select(n => Peers(Bench(n / 16, 5121 + n % 16), clock.Now, $"Injected {n}")).ToList();
        var real = Enumerable.Range(1, 21).Select(n => Peers(At($"203.0.113.{n}", 5121), clock.Now, "Real")).ToList();

        t.Merge(real, "https://new.example.org");
        t.Merge(madeUp, "https://list.example.org");
        t.Merge(madeUp, "https://list.example.org");
        var lines = alerts.TakeMessage().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Check(lines is [var line] && line.Contains("https://list.example.org") && line.Contains("2000"),
            $"alerts for a peer's 2000 made-up servers twice and another's 21: [{string.Join(" | ", lines)}]");

        t.Merge([], "https://list.example.org"); // it stops, and starts again
        t.Merge(madeUp, "https://list.example.org");
        Check(alerts.TakeMessage().Contains("https://list.example.org"),
            "a peer that floods again isn't alerted again");
    }

    // Only the server itself can make it EE here or give it a Discord link.
    private static void APeersReportIsNotCopied()
    {
        var clock = new Clock();
        var t = Tracker(clock);
        var server = At("203.0.113.10", 5121);
        t.Merge([Peers(server, clock.Now, "E", "peer-invite")], "peer");
        t.TakeDue();
        t.OnInfo(server, Info(5121));
        Check(t.Snapshot() is [{ Report: null }], $"a peer's report was copied: {Describe(t.Snapshot())}");

        t.OnReport(server, new ServerReport("own-invite"));
        Check(t.Snapshot() is [{ Report.DiscordInvite: "own-invite" }],
            $"the server's own report isn't kept: {Describe(t.Snapshot())}");
    }

    // NWN2ServerMod answers a BMRQ at its game port only with listed_address set, so most EE servers never send this
    // mirror a report. 20 of them first in a peer's list still leave room for its new server.
    private static void ServersThatNeverReportHereDontKeepOutAPeersNewOne()
    {
        var clock = new Clock();
        var t = Tracker(clock);
        var ee = Enumerable.Range(0, 20).Select(n => Bench(n, 5121)).ToList();
        foreach (var server in ee)
            t.OnCheckIn(server, 5121);
        foreach (var due in t.TakeDue())
            t.OnInfo(due.Endpoint, Info(due.Endpoint.Port)); // listed here, with no report

        var added = At("203.0.113.10", 5121);
        t.Merge([.. ee.Select(s => Peers(s, clock.Now, "EE", "invite")), Peers(added, clock.Now, "New")], "peer");
        Check(t.TakeDue().Any(d => d.Endpoint.Equals(added)),
            "a peer's new server isn't asked when 20 it has reports from, and this mirror hasn't, come first");
    }

    // A server another mirror has a report from, and this one hasn't, is asked for its own every 5 minutes, as often as
    // NWN2ServerMod checks in, not with every query.
    private static void AServerIsAskedForItsReportEvery5Minutes()
    {
        var clock = new Clock();
        var t = Tracker(clock);
        var server = At("203.0.113.10", 5121);
        t.OnCheckIn(server, 5121);
        t.TakeDue();
        t.OnInfo(server, Info(5121));

        var asked = 0;
        for (var merge = 0; merge < 20; merge++) // 10 minutes of merges
        {
            clock.Now += TimeSpan.FromSeconds(30);
            t.Merge([Peers(server, clock.Now, "EE", "invite")], "peer");
            foreach (var due in t.TakeDue())
            {
                asked += due.AskReport ? 1 : 0;
                t.OnInfo(due.Endpoint, Info(5121)); // it answers queries, never a BMRQ
            }
        }
        Check(asked == 2, $"a server without a report here was asked for it {asked} times in 10 minutes, not 2");
    }

    // 2000 check-ins that never answer, 16 from each of 125 addresses, fill the list; a real server still gets in.
    private static void WaitingCheckInsGiveWayToANewServer()
    {
        var clock = new Clock();
        var t = Tracker(clock);
        for (var n = 0; n < 2000; n++)
            t.OnCheckIn(Bench(n / 16, 5121 + n % 16), (ushort)(5121 + n % 16));
        t.TakeDue();

        clock.Now += TimeSpan.FromSeconds(1);
        var real = At("203.0.113.10", 5121);
        t.OnCheckIn(real, 5121);
        var asked = t.TakeDue().Any(d => d.Endpoint.Equals(real));
        t.OnInfo(real, Info(5121));
        Check(asked && t.Snapshot().Count == 1,
            $"a server checking in while waiting check-ins fill the list: asked {asked}, "
            + $"{t.Snapshot().Count} listed");
    }

    // 539 servers on one address, every one answering: 64 are listed. Legends' load balancer runs 50 and more modules,
    // more than 8 of them on one address (2026-12-16).
    private static void AnAddressListsAtMost64()
    {
        var clock = new Clock();
        var t = Tracker(clock);
        for (var minute = 0; minute < 3; minute++)
        {
            for (var port = 30000; port < 30539; port++)
                t.OnCheckIn(At("198.51.100.7", port), (ushort)port);
            foreach (var due in t.TakeDue())
                t.OnInfo(due.Endpoint, Info(due.Endpoint.Port));
            clock.Now += TimeSpan.FromMinutes(1);
        }
        Check(t.Snapshot().Count == 64, $"539 answering servers on one address: {t.Snapshot().Count} listed, not 64");
    }

    // One instance can report a port that another instance uses publicly.
    // Both instances of the same module must stay listed in either reply order.
    private static void DistinctNatMappedServersStayListed()
    {
        var first = At("203.0.113.10", 5121);
        var second = At("203.0.113.10", 5122);
        var replies = new[]
        {
            (Endpoint: first, ReportedPort: 5122),
            (Endpoint: second, ReportedPort: 5123),
        };

        foreach (var replyOrder in new[] { replies, replies.Reverse().ToArray() })
        {
            var tracker = Tracker(new Clock());
            tracker.OnCheckIn(first, 5122);
            tracker.OnCheckIn(second, 5123);
            tracker.TakeDue();

            foreach (var (endpoint, reportedPort) in replyOrder)
                tracker.OnInfo(endpoint, Info(reportedPort));

            var listed = tracker.Snapshot();
            Check(listed.Count == 2 && listed.All(server => server.Online)
                && listed.Any(server => server.Endpoint.Equals(first))
                && listed.Any(server => server.Endpoint.Equals(second)),
                $"Both NAT-mapped servers should be online when port {replyOrder[0].Endpoint.Port} replies first: {Describe(listed)}");
        }
    }

    private static void DuplicateNatResponsesAreCountedOnce()
    {
        var tracker = Tracker(new Clock());
        var reported = At("203.0.113.10", 5121);
        var alternate = At("203.0.113.10", 5122);
        var info = Info(5121) with { ActivePlayers = 3 };

        tracker.OnCheckIn(alternate, 5121);
        tracker.TakeDue();
        tracker.OnInfo(reported, info);
        tracker.OnInfo(alternate, info);

        var listed = tracker.Snapshot();
        Check(listed.Count == 1
            && listed[0].Online
            && listed[0].Endpoint.Equals(reported)
            && listed[0].Info?.ActivePlayers == 3,
            $"Expected one listing on port 5121 with 3 players: {Describe(listed)}");
    }

    // An address full of servers, one of which moves to a new port: its old port, offline, gives way to the new one.
    // Before, the old port held its place for a day (ForgetAfter), and the new one was refused.
    private static void AServerThatMovesPortTakesItsOldPortsPlace()
    {
        var clock = new Clock();
        var t = Tracker(clock);
        for (var port = 30000; port < 30064; port++)
            t.OnCheckIn(At("198.51.100.7", port), (ushort)port);
        foreach (var due in t.TakeDue())
            t.OnInfo(due.Endpoint, Info(due.Endpoint.Port));
        var full = t.Snapshot().Count;

        var left = At("198.51.100.7", 30000);
        for (var step = 0; step < 12; step++) // 6 minutes, every server answering but the one that left
        {
            clock.Now += TimeSpan.FromSeconds(30);
            foreach (var due in t.TakeDue().Where(d => !d.Endpoint.Equals(left)))
                t.OnInfo(due.Endpoint, Info(due.Endpoint.Port));
        }

        var moved = At("198.51.100.7", 31000);
        t.OnCheckIn(moved, 31000);
        foreach (var due in t.TakeDue().Where(d => d.Endpoint.Equals(moved)))
            t.OnInfo(due.Endpoint, Info(due.Endpoint.Port));
        var listed = t.Snapshot();
        var isNew = listed.Any(s => s.Endpoint.Equals(moved) && s.Online);
        var isOld = listed.Any(s => s.Endpoint.Equals(left));
        Check(isNew && !isOld && listed.Count == full,
            $"a server that moved port on a full address ({full} listed): new port listed {isNew}, "
            + $"old port still listed {isOld}, {listed.Count} listed");
    }

    // Reports can state any address, so check-ins can wait on someone else's; its own server is still asked.
    private static void WaitingCheckInsOnAnAddressGiveWayToItsServer()
    {
        var clock = new Clock();
        var t = Tracker(clock);
        for (var port = 40000; port < 40128; port++)
            t.OnCheckIn(At("203.0.113.10", port), (ushort)port);

        clock.Now += TimeSpan.FromSeconds(1);
        var real = At("203.0.113.10", 5121);
        t.OnCheckIn(real, 5121);
        Check(t.TakeDue().Any(d => d.Endpoint.Equals(real)),
            "a server whose address has 128 check-ins waiting isn't asked");
    }

    private static void ARangeInTheBlockedListIsBlocked()
    {
        var clock = new Clock();
        var t = Tracker(clock);
        var listed = At("198.51.100.20", 5121);
        t.OnCheckIn(listed, 5121);
        t.TakeDue();
        t.OnInfo(listed, Info(5121));

        var errors = new List<string>();
        t.SetBlocked(ServerLists.ParseBlocked(["198.51.100.0/24 # a range", "192.0.2.5", "192.0.2.6:5121"], errors));
        Check(errors.Count == 0, $"the blocked list didn't read: {string.Join("; ", errors)}");
        Check(t.Snapshot().Count == 0, $"a listed server in a blocked range is kept: {Describe(t.Snapshot())}");

        IPEndPoint[] checkIns =
            [At("198.51.100.7", 5121), At("192.0.2.5", 5121), At("192.0.2.6", 5121), At("192.0.2.6", 5122)];
        foreach (var server in checkIns)
            t.OnCheckIn(server, (ushort)server.Port);
        var asked = t.TakeDue().Select(d => d.Endpoint.ToString()).ToList();
        Check(asked is ["192.0.2.6:5122"], $"blocked check-ins were asked: {string.Join(", ", asked)}");
    }
}
