// Which servers exist, when each is polled and when it's offline.
// The rules follow Skywing's NWServerTracker.cs and NWGameServer.cs (see NOTICE).

using System.Net;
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

    // A server no mirror has heard from for a day is dropped, by every mirror alike.
    private static readonly TimeSpan ForgetAfter = TimeSpan.FromDays(1);

    // A server another mirror heard from more recently is left to that one until it has been quiet this long, well
    // inside the 5 minutes to offline; then this mirror polls it as well.
    private static readonly TimeSpan StandBy = TimeSpan.FromMinutes(2);

    private static readonly TimeSpan KnownRetry = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan CheckInTimeout = TimeSpan.FromMinutes(2);
    public const int MaxServers = 2000; // bounds what forged check-ins can add

    // The most servers on one address in the list was 4 (2026-12-13), and a check-in can add two
    // entries: the port it names and the port it came from. Twice the 8 that makes, so one host
    // can't fill the list.
    private const int MaxPerAddress = 16;

    private sealed class Entry
    {
        public required ServerState State;
        public DateTimeOffset NextPoll;
    }

    private readonly Lock _lock = new();
    private readonly Dictionary<IPEndPoint, Entry> _servers = [];
    private Dictionary<IPEndPoint, KnownServer> _known = [];
    private HashSet<string> _blocked = [];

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

    /// Takes in another mirror's list. A server new here is added, and one the other mirror heard from more recently
    /// takes its copy and is left to it until it has gone quiet for StandBy.
    public void Merge(IEnumerable<ServerState> servers, string from)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            foreach (var theirs in servers)
                MergeOne(theirs, from, now);
        }
    }

    /// Replaces the blocked list (ip or ip:port) and drops any server on it.
    public void SetBlocked(HashSet<string> blocked)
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

            Seen(entry, entry.State with { Info = info });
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

    /// The servers to query now, and whether each is listed. Call about once a second.
    public List<(IPEndPoint Endpoint, bool Listed)> TakeDue()
    {
        var due = new List<(IPEndPoint, bool)>();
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

                due.Add((endpoint, state.Listed));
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

    private void MergeOne(ServerState theirs, string from, DateTimeOffset now)
    {
        if (!theirs.Listed || theirs.LastSeen is not { } reported || IsBlocked(theirs.Endpoint))
            return;
        var seen = reported < now ? reported : now; // a clock ahead can't keep a server listed past the day
        if (now - seen >= ForgetAfter)
            return;

        var online = now - seen < OfflineAfter;
        var known = _known.GetValueOrDefault(theirs.Endpoint);
        var copy = theirs with
        {
            ListedAs = known?.Line,
            World = known?.World ?? "",
            Online = online,
            Report = online ? theirs.Report : null,
            LastSeen = seen,
        };
        if (_servers.TryGetValue(theirs.Endpoint, out var entry))
        {
            if (entry.State.LastSeen >= seen)
                return;
            entry.State = copy with { FirstSeen = entry.State.FirstSeen };
        }
        else
        {
            if (!HasRoom(theirs.Endpoint))
                return;
            _servers[theirs.Endpoint] = entry = new Entry { State = copy };
            SayIfFull(theirs.Endpoint);
            if (copy.Name.Length > 0)
                alerts.Post($"{NewServer(copy, copy.Name)} Listed by {from}.");
        }

        // Left to the mirror that heard from it, until it goes quiet there.
        if (entry.NextPoll < seen + StandBy)
            entry.NextPoll = seen + StandBy;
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

    private void Track(IPEndPoint endpoint)
    {
        var now = time.GetUtcNow();
        if (_servers.TryGetValue(endpoint, out var entry))
        {
            // A check-in from a server we think is offline: look now.
            if (entry.State is { Online: false, Listed: true })
                entry.NextPoll = now;
        }
        else if (!IsBlocked(endpoint) && HasRoom(endpoint))
        {
            var known = _known.GetValueOrDefault(endpoint);
            var state = new ServerState { Endpoint = endpoint, ListedAs = known?.Line, World = known?.World ?? "", FirstSeen = now };
            _servers[endpoint] = new Entry { State = state, NextPoll = now };
            SayIfFull(endpoint);
        }
    }

    /// Room in the list, and on its address unless it's in the known list.
    private bool HasRoom(IPEndPoint endpoint) =>
        _servers.Count < MaxServers && (_known.ContainsKey(endpoint) || CountAt(endpoint.Address) < MaxPerAddress);

    private int CountAt(IPAddress address) => _servers.Keys.Count(e => e.Address.Equals(address));

    /// Said once, when the list or an address has just filled up: a person may want to block it.
    private void SayIfFull(IPEndPoint added)
    {
        if (_servers.Count == MaxServers)
            alerts.Post($"The list is full ({MaxServers}); new servers are refused until some are forgotten.");
        if (!_known.ContainsKey(added) && CountAt(added.Address) == MaxPerAddress)
            alerts.Post($"{added.Address} has {MaxPerAddress} servers and check-ins; more from it are refused until some are forgotten.");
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

    private bool IsBlocked(IPEndPoint endpoint) =>
        _blocked.Contains(endpoint.Address.ToString()) || _blocked.Contains(endpoint.ToString());
}
