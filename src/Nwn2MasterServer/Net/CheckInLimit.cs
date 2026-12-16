using System.Net;
using Nwn2MasterServer.Tracking;

namespace Nwn2MasterServer.Net;

/// How many check-ins each address may send in a minute. Every check-in is answered with two
/// packets to the address it came from, which can be forged, so a flood could aim them at
/// someone else.
public sealed class CheckInLimit(TimeProvider time)
{
    // NWN2ServerMod checks in every 5 minutes and xp_serverlist every minute, and the most servers
    // on one address in the list was 4 (2026-12-13): a few check-ins a minute. 30 leaves room. An
    // address may list 64 (ServerTracker), as many as Legends' load balancer could put on one
    // (2026-12-16): 13 a minute through NWN2ServerMod.
    public const int PerAddress = 30;

    // Every server the list can hold, each from its own address, twice over. Past this, new
    // addresses wait for the next minute, so forged senders can't grow the table.
    public const int MaxAddresses = 2 * ServerTracker.MaxServers;

    public enum Verdict
    {
        Allowed,
        Dropped,
        Flood, // the address has just gone over PerAddress; the rest of its minute is dropped
        Full, // the first address turned away this minute because MaxAddresses have checked in
    }

    private readonly Dictionary<IPAddress, int> _counts = [];
    private long _minute;
    private bool _full;

    /// Counts a check-in. Only the check-in socket's receive loop calls this, one at a time.
    public Verdict Take(IPAddress sender)
    {
        StartMinute();
        if (_counts.TryGetValue(sender, out var count))
            return Next(sender, count);
        if (_counts.Count < MaxAddresses)
        {
            _counts[sender] = 1;
            return Verdict.Allowed;
        }

        var first = !_full;
        _full = true;
        return first ? Verdict.Full : Verdict.Dropped;
    }

    /// Another check-in from an address already counted this minute.
    private Verdict Next(IPAddress sender, int count)
    {
        if (count > PerAddress)
            return Verdict.Dropped;
        _counts[sender] = count + 1;
        return count < PerAddress ? Verdict.Allowed : Verdict.Flood;
    }

    private void StartMinute()
    {
        var minute = time.GetUtcNow().ToUnixTimeSeconds() / 60;
        if (minute == _minute)
            return;
        _minute = minute;
        _full = false;
        _counts.Clear();
    }
}
