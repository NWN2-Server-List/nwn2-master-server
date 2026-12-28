// Players over time (docs/API.md, History): for each listed server, each world and the whole list, the most players
// seen in every 5 minutes of the last day and every hour of the last 30 days.

using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Nwn2MasterServer.Tracking;

public sealed class PlayerHistory(IOptions<MasterOptions> options, ServerTracker tracker, TimeProvider time,
    ILogger<PlayerHistory> log) : BackgroundService
{
    private const int SaveEveryMinutes = 5;

    public const int DayStep = 300, DaySteps = 288;      // 5 minutes, for a day
    public const int MonthStep = 3600, MonthSteps = 720; // an hour, for 30 days

    // A step holds its most players, or one of these. Both are below any player count, so the most wins.
    public const short Offline = -1;
    public const short None = -2; // no sample: the master wasn't running, or didn't list the server

    // A history is about 2 KB. Every server the list can hold, twice over: the listed ones and as many that have gone.
    // A host can keep listing servers on new ports, so past this the history sampled longest ago goes.
    public const int MaxHistories = 2 * ServerTracker.MaxServers;

    /// The key of the whole list's history.
    public const string Everyone = "all";

    /// One range of a history: when its first step began, the seconds in a step, and each step's value, oldest first.
    public sealed record Range(long Start, int Step, short[] Peaks);

    private sealed class Series(int step, int steps)
    {
        public long Last;                                           // the newest step: unix time / step
        public short[] Peaks = [.. Enumerable.Repeat(None, steps)]; // oldest first, ending at Last

        /// Moves on to the step now is in. The steps passed over have no sample.
        private void MoveTo(long now)
        {
            var passed = (int)Math.Min(now / step - Last, steps);
            if (passed <= 0)
                return;
            Array.Copy(Peaks, passed, Peaks, 0, steps - passed);
            Array.Fill(Peaks, None, steps - passed, passed);
            Last = now / step;
        }

        public void Add(long now, short value)
        {
            MoveTo(now);
            Peaks[^1] = Math.Max(Peaks[^1], value);
        }

        public Range At(long now)
        {
            MoveTo(now);
            return new Range((Last - steps + 1) * step, step, [.. Peaks]);
        }
    }

    private sealed class History
    {
        public Series Day = new(DayStep, DaySteps);
        public Series Month = new(MonthStep, MonthSteps);
        public long Sampled; // unix time of its last sample
    }

    /// The file: each history, and the addresses whose server's history is kept under an instance id.
    private sealed record Saved(long Sampled, long DayLast, short[] Day, long MonthLast, short[] Month);
    private sealed record SavedFile(Dictionary<string, Saved> Histories, Dictionary<string, string> Instances);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, History> _histories = [];
    private readonly Dictionary<string, string> _instances = []; // address -> the instance last there
    private readonly string _path = MasterOptions.Resolve(options.Value.HistoryFile);

    public int Count
    {
        get { lock (_lock) return _histories.Count; }
    }

    /// A sample a minute from the tracker's last poll, saved every 5 minutes and when the master stops.
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        Load();
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
            for (var minute = 1; await timer.WaitForNextTickAsync(stop); minute++)
            {
                Record(tracker.Snapshot());
                if (minute % SaveEveryMinutes == 0)
                    Save();
            }
        }
        finally
        {
            Save();
        }
    }

    /// A server's history is kept by the address it is listed at. For one in the known list that is its line there,
    /// so the history follows a host name to a new IP; for any other it is ip:port.
    public static string AddressKey(string address) => "server:" + address.Trim().ToLowerInvariant();

    public static string AddressKey(ServerState s) => AddressKey(s.Address);

    /// A server that reports an instance id is one server of its world wherever it runs (a load balancer moves it
    /// between addresses and ports). Its history is kept under the id, so it follows the server.
    private static string? InstanceKey(ServerState s) =>
        s.Report is { InstanceId: not "" } report
            ? $"instance:{report.InstanceId}@{s.ShownWorld.Trim().ToLowerInvariant()}"
            : null;

    /// Where a server's history is kept: under the instance id it reported last, else under its address.
    public string KeyOf(ServerState s)
    {
        lock (_lock)
            return _instances.GetValueOrDefault(AddressKey(s), AddressKey(s));
    }

    /// Servers are in one world when its name matches, whatever the case.
    public static string? WorldKey(string world) =>
        world.Trim() is { Length: > 0 } name ? "world:" + name.ToLowerInvariant() : null;

    /// Takes a sample of every listed server, its world and the whole list.
    public void Record(List<ServerState> servers)
    {
        var now = time.GetUtcNow().ToUnixTimeSeconds();
        lock (_lock)
        {
            // A server that moves leaves its old address listed as online for a few minutes, with the same id: the
            // one heard from last is the instance.
            var holders = servers.Where(s => s.Online && InstanceKey(s) is not null)
                .GroupBy(s => InstanceKey(s)!)
                .ToDictionary(g => g.Key, g => g.MaxBy(s => s.LastSeen)!.Endpoint);

            var worlds = new Dictionary<string, int>();
            var everyone = 0;
            foreach (var s in servers)
            {
                int players = s.Online ? s.Info!.ActivePlayers : Offline;
                if (KeyFor(s, holders) is not { } key)
                    continue; // the address an instance has left: its players are counted where it is now
                Add(key, now, players);
                if (s.Online)
                    everyone += players;

                // A world is offline when all its servers are.
                if (WorldKey(s.ShownWorld) is { } world)
                {
                    var sum = worlds.GetValueOrDefault(world, Offline);
                    worlds[world] = s.Online ? Math.Max(sum, 0) + players : sum;
                }
            }
            foreach (var (world, players) in worlds)
                Add(world, now, players);
            Add(Everyone, now, everyone);
            Forget(now);
        }
    }

    /// The history kept under a key, as of now, or null. The whole list's is never null: before its first sample
    /// it is empty, so a page can tell this mirror from one without history.
    public (Range Day, Range Month)? Read(string key)
    {
        var now = time.GetUtcNow().ToUnixTimeSeconds();
        lock (_lock)
        {
            var history = _histories.GetValueOrDefault(key) ?? (key == Everyone ? new History() : null);
            return history is null ? null : (history.Day.At(now), history.Month.At(now));
        }
    }

    public void Load()
    {
        try
        {
            if (!File.Exists(_path))
                return;
            var saved = JsonSerializer.Deserialize<SavedFile>(File.ReadAllText(_path));
            lock (_lock)
            {
                foreach (var (key, s) in (saved?.Histories ?? [])
                    .Where(h => h.Value is { Day.Length: DaySteps, Month.Length: MonthSteps })
                    .OrderByDescending(h => h.Value.Sampled).Take(MaxHistories))
                {
                    _histories[key] = new History
                    {
                        Day = { Last = s.DayLast, Peaks = s.Day },
                        Month = { Last = s.MonthLast, Peaks = s.Month },
                        Sampled = s.Sampled,
                    };
                }
                foreach (var (address, instance) in saved?.Instances ?? [])
                {
                    if (_histories.ContainsKey(instance))
                        _instances[address] = instance;
                }
            }
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            log.LogWarning("Couldn't read {File} ({Error}); the history starts empty.", _path, e.Message);
        }
    }

    public void Save()
    {
        SavedFile saved;
        lock (_lock)
        {
            saved = new SavedFile(_histories.ToDictionary(h => h.Key, h => new Saved(h.Value.Sampled,
                h.Value.Day.Last, [.. h.Value.Day.Peaks], h.Value.Month.Last, [.. h.Value.Month.Peaks])), new(_instances));
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(saved));
            File.Move(_path + ".tmp", _path, overwrite: true);
        }
        catch (IOException e)
        {
            log.LogError("Couldn't save {File}: {Error}", _path, e.Message);
        }
    }

    /// Where a server's sample goes: under its instance id when it reports one, else under its address. Null for a
    /// server whose id another one holds.
    private string? KeyFor(ServerState s, Dictionary<string, IPEndPoint> holders)
    {
        var address = AddressKey(s);

        // Offline, or its report hasn't come yet: taken to be the server that was there.
        if (!s.Online || s.Report is null)
            return _instances.GetValueOrDefault(address, address);

        if (InstanceKey(s) is not { } instance)
        {
            _instances.Remove(address);
            return address;
        }
        if (!holders[instance].Equals(s.Endpoint))
            return null;

        if (_instances.GetValueOrDefault(address) != instance)
        {
            // It is here now and nowhere else. On its first sample with an id, what the address has is its own.
            foreach (var old in _instances.Where(a => a.Value == instance).Select(a => a.Key).ToList())
                _instances.Remove(old);
            _instances[address] = instance;
            if (!_histories.ContainsKey(instance) && _histories.Remove(address, out var own))
                _histories[instance] = own;
        }
        return instance;
    }

    private void Add(string key, long now, int players)
    {
        if (!_histories.TryGetValue(key, out var history))
        {
            // A history starts with a server online, so an address a server has left doesn't get one.
            if (players == Offline)
                return;
            _histories[key] = history = new History();
        }

        var value = (short)Math.Min(players, short.MaxValue);
        history.Day.Add(now, value);
        history.Month.Add(now, value);
        history.Sampled = now;
    }

    /// Drops what has no sample in 30 days, and past MaxHistories the ones sampled longest ago.
    private void Forget(long now)
    {
        var gone = _histories.Where(h => now - h.Value.Sampled >= MonthStep * MonthSteps).Select(h => h.Key).ToList();
        if (_histories.Count - gone.Count > MaxHistories)
        {
            gone.AddRange(_histories.Where(h => !gone.Contains(h.Key)).OrderBy(h => h.Value.Sampled)
                .Take(_histories.Count - gone.Count - MaxHistories).Select(h => h.Key));
        }
        foreach (var key in gone)
            _histories.Remove(key);
        foreach (var address in _instances.Where(a => !_histories.ContainsKey(a.Value)).Select(a => a.Key).ToList())
            _instances.Remove(address);
    }
}
