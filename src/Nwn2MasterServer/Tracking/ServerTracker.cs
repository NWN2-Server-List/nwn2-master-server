// Which servers exist, when each is polled and when it's offline.
// The rules follow Skywing's NWServerTracker.cs and NWGameServer.cs (see NOTICE).

using System.Net;
using System.Net.Sockets;
using Nwn2MasterServer.Net;
using Nwn2MasterServer.Protocol;

namespace Nwn2MasterServer.Tracking;

public sealed class ServerTracker(TimeProvider time, AlertService alerts, ILogger<ServerTracker> log)
{
    // Skywing's timings.
    private static readonly TimeSpan OfflineAfter = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PollJitter = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan OfflineRetry = TimeSpan.FromHours(1);

    // A listed server not heard from for a day is dropped.
    private static readonly TimeSpan ForgetAfter = TimeSpan.FromDays(1);

    private static readonly TimeSpan KnownRetry = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan CheckInTimeout = TimeSpan.FromMinutes(2);
    public const int MaxServers = 2000; // bounds what forged check-ins can add

    // The most servers on one address in the list was 4 (2026-12-13), then Legends' load balancer ran more than 8 of its
    // 50 and more modules on one, moving them between addresses and ports (2026-12-16). 64 holds all of those on one
    // address, and one host still can't fill the list. A server that moves leaves its old port listed, offline, for a
    // day (ForgetAfter): past this, an offline one gives way to a new one (RoomToList).
    private const int MaxListedPerAddress = 64;

    // A check-in can add two entries, the port it names and the port it came from: twice the above. Past this a new one
    // takes the place of the address's oldest, so check-ins stated at someone else's address can't keep its own server
    // out.
    private const int MaxWaitingPerAddress = 2 * MaxListedPerAddress;

    // A mirror in Follow can have this one ask new servers as often as one address can by checking in, and as many it
    // has as offline asked again: CheckInLimit's PerAddress a minute each, at two merges a minute. A new mirror hears
    // of the 21 listed (2026-12-13) in two merges.
    private const int HintsPerMerge = CheckInLimit.PerAddress / 2;

    // NWN2ServerMod checks in with its masters every 5 minutes, and answers a BMRQ at its game port only with
    // listed_address set (its MasterServer.cpp), so most servers another mirror has a report from never answer this
    // one. They are asked at that pace, not with every query.
    private static readonly TimeSpan ReportRetry = TimeSpan.FromMinutes(5);

    // The live lists held 21 servers (2026-12-13), so a mirror's list with more than this new here is a flood.
    private const int HintsAlert = 100;

    private sealed class Entry
    {
        public required ServerState State;
        public DateTimeOffset NextPoll;
        public long Added; // the order entries came in, so the check-in that has waited longest gives way first
        public bool AskReport; // BMRQ with its next query: another mirror has a report from it and this one doesn't
        public DateTimeOffset ReportAsked; // when AskReport was last set
    }

    private readonly Lock _lock = new();
    private readonly Dictionary<IPEndPoint, Entry> _servers = [];
    private Dictionary<IPEndPoint, KnownServer> _known = [];
    private BlockedList _blocked = new();
    private long _added;
    private readonly HashSet<string> _flooding = []; // mirrors whose last list had more than HintsAlert new here

    /// Restores a previous run's servers.
    public void Load(IEnumerable<ServerState> saved)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            foreach (var state in saved)
            {
                var online = state.Listed && now - state.LastSeen < OfflineAfter;
                var loaded = state with { Online = online, Report = online ? state.Report : null };
                _servers[state.Endpoint] = new Entry { State = loaded, NextPoll = now };
            }
        }
    }

    /// Replaces the known list: endpoint to its line and world in the file.
    public void SetKnown(Dictionary<IPEndPoint, KnownServer> known)
    {
        lock (_lock)
        {
            _known = known;
            ApplyKnown();
        }
    }

    /// Takes in another mirror's list as hints. A server it heard from in the last OfflineAfter is asked here as if it
    /// had checked in (MayHint), and is listed once it answers this mirror; nothing the other mirror says about it is
    /// kept. Up to HintsPerMerge new servers are asked, and apart from those, up to as many this mirror has as offline
    /// are asked again now. One the other mirror has a report from, and this one hasn't, is asked for its own.
    public void Merge(IEnumerable<ServerState> servers, string from)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            var mirror = MirrorAddress(from);
            var heard = servers.Where(s => s.Listed && now - s.LastSeen < OfflineAfter && MayHint(s.Endpoint, mirror))
                .ToList();
            AskAgain(heard.Where(s => _servers.ContainsKey(s.Endpoint)), now);
            var fresh = heard.Where(s => !_servers.ContainsKey(s.Endpoint)).ToList();
            SayIfFlooding(from, fresh.Count);
            AskNew(fresh, from, now);
        }
    }

    /// Replaces the blocked list (ip, ip:port or range) and drops any server on it.
    public void SetBlocked(BlockedList blocked)
    {
        lock (_lock)
        {
            _blocked = blocked;
            foreach (var endpoint in _servers.Keys.Where(IsBlocked).ToList())
                _servers.Remove(endpoint);
        }
    }

    /// A BMST check-in. Like Skywing's master, tries the port it came from as well as the
    /// port it names, for NATs that move the port.
    public void OnCheckIn(IPEndPoint sender, ushort dataPort)
    {
        lock (_lock)
        {
            if (dataPort != 0)
                Track(new IPEndPoint(sender.Address, dataPort));
            if (sender.Port != dataPort)
                Track(sender);
        }
    }

    public void OnInfo(IPEndPoint sender, ServerInfo info)
    {
        lock (_lock)
        {
            if (Polled(sender) is not { } entry)
                return;

            // Behind a NAT a server can answer at both its outside port and the port it reports.
            // Skywing's master keeps the reported one.
            if (info.DataPort != sender.Port
                && _servers.TryGetValue(new IPEndPoint(sender.Address, info.DataPort), out var reported)
                && reported.State is { Online: true, Info: { } other }
                && other.ModuleName == info.ModuleName && other.MaxPlayers == info.MaxPlayers)
            {
                _servers.Remove(sender);
                return;
            }

            // Several check-ins on one address can answer at once; past MaxListedPerAddress, with none offline to give
            // way, the rest are dropped.
            var listing = !entry.State.Listed && !_known.ContainsKey(sender);
            if (listing && !RoomToList(sender))
            {
                _servers.Remove(sender);
                return;
            }

            Seen(entry, entry.State with { Info = info });
            if (listing && CountAt(sender.Address).Online == MaxListedPerAddress)
                alerts.Post($"{sender.Address} has {MaxListedPerAddress} servers online; more from it are refused "
                    + "until some go offline.");
        }
    }

    public void OnName(IPEndPoint sender, string name)
    {
        lock (_lock)
        {
            if (Polled(sender) is { } entry)
            {
                SayIfNew(entry.State, name);
                Seen(entry, entry.State with { Name = name });
            }
        }
    }

    public void OnDetails(IPEndPoint sender, ServerDetails details)
    {
        lock (_lock)
        {
            if (Polled(sender) is { } entry)
                Seen(entry, entry.State with { Details = details });
        }
    }

    /// A BMRP report for the server at its game port. Kept until the next one or until it's offline.
    public void OnReport(IPEndPoint server, ServerReport report)
    {
        lock (_lock)
        {
            if (Polled(server) is { } entry)
                entry.State = entry.State with { Report = report };
        }
    }

    /// The servers to query now, whether each is listed and whether to ask for its report. Call about once a second.
    public List<(IPEndPoint Endpoint, bool Listed, bool AskReport)> TakeDue()
    {
        var due = new List<(IPEndPoint, bool, bool)>();
        lock (_lock)
        {
            var now = time.GetUtcNow();
            foreach (var (endpoint, entry) in _servers.ToList())
            {
                var state = entry.State;
                var known = state.ListedAs is not null;
                var quiet = now - (state.LastSeen ?? state.FirstSeen);

                if (state.Online && quiet >= OfflineAfter)
                {
                    entry.State = state = state with { Online = false, Report = null };
                    log.LogInformation("{Server} ({Name}) went offline", state.Address, state.Name);
                }

                // Check-ins that never answered, and servers long gone.
                if (!known && quiet >= (state.Listed ? ForgetAfter : CheckInTimeout))
                {
                    _servers.Remove(endpoint);
                    continue;
                }

                if (now < entry.NextPoll)
                    continue;

                due.Add((endpoint, state.Listed, entry.AskReport));
                entry.AskReport = false;
                entry.NextPoll = state.Online ? now + PollInterval + PollJitter * Random.Shared.NextDouble()
                    : known ? now + KnownRetry
                    : state.Listed ? now + OfflineRetry
                    : DateTimeOffset.MaxValue; // a check-in gets one try
            }
        }
        return due;
    }

    /// Every listed server.
    public List<ServerState> Snapshot()
    {
        lock (_lock)
            return _servers.Values.Select(e => e.State).Where(s => s.Listed).ToList();
    }

    private Entry? Polled(IPEndPoint sender) => _servers.GetValueOrDefault(sender);

    /// Servers the other mirror heard from that this one has: up to HintsPerMerge it has as offline are asked again
    /// now, and one without the report the other has is asked for its own.
    private void AskAgain(IEnumerable<ServerState> heard, DateTimeOffset now)
    {
        var asked = 0;
        foreach (var theirs in heard)
        {
            var entry = _servers[theirs.Endpoint];
            if (theirs.Report is not null && entry.State is { Listed: true, Report: null })
                AskForReport(entry, now);
            if (asked == HintsPerMerge || entry.State is not { Listed: true, Online: false })
                continue;
            entry.NextPoll = now;
            asked++;
        }
    }

    /// Up to HintsPerMerge servers new here are asked as if they had checked in.
    private void AskNew(List<ServerState> heard, string from, DateTimeOffset now)
    {
        var asked = 0;
        foreach (var theirs in heard)
        {
            if (asked == HintsPerMerge)
                return;
            if (Track(theirs.Endpoint) is not { } entry)
                continue;
            if (theirs.Report is not null)
                AskForReport(entry, now);
            log.LogDebug("{Mirror} lists {Server}; asking it", from, theirs.Endpoint);
            asked++;
        }
    }

    /// Where a mirror's hints come from, as far as its URL says. A host name counts as public.
    private static IPAddress MirrorAddress(string mirror)
    {
        if (!Uri.TryCreate(mirror, UriKind.Absolute, out var uri))
            return IPAddress.None;
        if (uri.IsLoopback)
            return IPAddress.Loopback;
        return IPAddress.TryParse(uri.Host, out var address) ? address : IPAddress.None;
    }

    /// IPv4 only, as check-ins are, and a private address only from a mirror on a private network, as a report may
    /// state one (MasterService.MayState), so a mirror can't have this one knock on its own network.
    private static bool MayHint(IPEndPoint hint, IPAddress mirror) =>
        hint.AddressFamily == AddressFamily.InterNetwork && MasterService.MayState(hint.Address, mirror);

    /// One alert when a mirror's list has more than HintsAlert servers new here, another only after one that hasn't.
    private void SayIfFlooding(string from, int fresh)
    {
        if (fresh <= HintsAlert)
            _flooding.Remove(from);
        else if (_flooding.Add(from))
            alerts.Post($"{from} lists {fresh} servers new here; {HintsPerMerge} are asked a merge.");
    }

    /// A BMRQ with the server's next query, every ReportRetry.
    private static void AskForReport(Entry entry, DateTimeOffset now)
    {
        if (now - entry.ReportAsked < ReportRetry)
            return;
        entry.AskReport = true;
        entry.ReportAsked = now;
    }

    private void ApplyKnown()
    {
        foreach (var entry in _servers.Values)
        {
            var known = _known.GetValueOrDefault(entry.State.Endpoint);
            entry.State = entry.State with { ListedAs = known?.Line, World = known?.World ?? "" };
        }
        foreach (var endpoint in _known.Keys)
            Track(endpoint);
    }

    /// A check-in, a hint or a known server. A new one is added and asked at once, unless it's blocked or there is no
    /// room; one we think is offline is asked now. Returns the entry added, if one was.
    private Entry? Track(IPEndPoint endpoint)
    {
        var now = time.GetUtcNow();
        if (_servers.TryGetValue(endpoint, out var entry))
        {
            // A check-in from a server we think is offline: look now.
            if (entry.State is { Online: false, Listed: true })
                entry.NextPoll = now;
            return null;
        }

        var full = _servers.Count >= MaxServers;
        if (IsBlocked(endpoint) || !MakeRoom(endpoint))
            return null;

        var known = _known.GetValueOrDefault(endpoint);
        var state = new ServerState { Endpoint = endpoint, ListedAs = known?.Line, World = known?.World ?? "", FirstSeen = now };
        _servers[endpoint] = entry = new Entry { State = state, NextPoll = now, Added = ++_added };
        if (!full && _servers.Count == MaxServers) // said once, when it fills: a person may want to block someone
            alerts.Post($"The list is full ({MaxServers}); a new server takes the place of the check-in that has "
                + "waited longest, and is refused when none is waiting.");
        return entry;
    }

    /// Room on its address, unless it's in the known list, and in the list. A check-in still waiting for an answer
    /// gives way, the address's oldest when it has MaxWaitingPerAddress and the list's oldest when the list is full.
    /// Listed servers never do here; an offline one may once a new one answers (RoomToList).
    private bool MakeRoom(IPEndPoint endpoint) =>
        (_known.ContainsKey(endpoint) || MakeRoomAt(endpoint.Address))
        && (_servers.Count < MaxServers || DropOldestWaiting(null));

    private bool MakeRoomAt(IPAddress address)
    {
        var (online, _, waiting) = CountAt(address);
        return online < MaxListedPerAddress && (waiting < MaxWaitingPerAddress || DropOldestWaiting(address));
    }

    /// The address's listed servers online and offline, and its check-ins still waiting for an answer.
    private (int Online, int Offline, int Waiting) CountAt(IPAddress address)
    {
        var at = _servers.Where(s => s.Key.Address.Equals(address)).Select(s => s.Value.State).ToList();
        var online = at.Count(s => s is { Listed: true, Online: true });
        var offline = at.Count(s => s is { Listed: true, Online: false });
        return (online, offline, at.Count - online - offline);
    }

    /// Whether a server that has answered may be listed: its address has fewer than MaxListedPerAddress, or one of
    /// them, offline, gives way to it. A server that moves port leaves the old one listed for a day (ForgetAfter).
    private bool RoomToList(IPEndPoint newcomer)
    {
        var (online, offline, _) = CountAt(newcomer.Address);
        return online + offline < MaxListedPerAddress || DropOldestOffline(newcomer);
    }

    /// Drops the offline server on the newcomer's address heard from longest ago, if there is one. One in the known
    /// list stays.
    private bool DropOldestOffline(IPEndPoint newcomer)
    {
        var oldest = _servers
            .Where(s => s.Key.Address.Equals(newcomer.Address))
            .Where(s => s.Value.State is { Listed: true, Online: false, ListedAs: null })
            .OrderBy(s => s.Value.State.LastSeen ?? s.Value.State.FirstSeen)
            .Select(s => s.Key)
            .FirstOrDefault();
        if (oldest is null)
            return false;
        _servers.Remove(oldest);
        log.LogInformation("{Old}, offline, gives way to {New} on its address", oldest, newcomer);
        return true;
    }

    /// Drops the check-in that has waited longest for an answer, on the address or anywhere, if there is one. One in
    /// the known list stays.
    private bool DropOldestWaiting(IPAddress? at)
    {
        IPEndPoint? oldest = null;
        var first = long.MaxValue;
        foreach (var (endpoint, entry) in _servers)
        {
            if (entry.State is { Listed: false, ListedAs: null } && (at is null || endpoint.Address.Equals(at))
                && entry.Added < first)
                (oldest, first) = (endpoint, entry.Added);
        }
        return oldest is not null && _servers.Remove(oldest);
    }

    /// A listed server named for the first time is new to this master.
    private void SayIfNew(ServerState state, string name)
    {
        if (state is { Listed: true, Name: "" } && name.Length > 0)
            alerts.Post(NewServer(state, name));
    }

    private static string NewServer(ServerState state, string name) =>
        $"New server {AlertService.Quote(name)} at {state.Address}, module {AlertService.Quote(state.Info!.ModuleName)}.";

    private void Seen(Entry entry, ServerState updated)
    {
        var now = time.GetUtcNow();
        var wasOnline = entry.State.Online;
        entry.State = updated with { Online = updated.Listed, LastSeen = now };

        if (!wasOnline && entry.State.Online)
        {
            entry.NextPoll = now; // it was only asked for BNXR until now
            log.LogInformation("{Server} is online (module {Module})", entry.State.Address, updated.Info!.ModuleName);
        }
    }

    private bool IsBlocked(IPEndPoint endpoint) => _blocked.Contains(endpoint);
}
