using System.Net;
using System.Net.Sockets;
using Nwn2MasterServer.Protocol;

namespace Nwn2MasterServer.Tracking;

/// A server's entry in the known-servers list.
public sealed record KnownServer(string Line, string World);

/// Reads the lists in the data folder. Text after # is a comment; bad lines go to errors.
public static class ServerLists
{
    /// host:port per line, then optionally | and the world the server belongs to.
    public static List<(string Host, ushort Port, string World)> ParseKnown(IEnumerable<string> lines, List<string> errors)
    {
        var known = new List<(string Host, ushort Port, string World)>();
        foreach (var line in Entries(lines))
        {
            var parts = line.Split('|', 2, StringSplitOptions.TrimEntries);
            var colon = parts[0].LastIndexOf(':');
            if (colon > 0 && ushort.TryParse(parts[0][(colon + 1)..], out var port) && port != 0)
                known.Add((parts[0][..colon].ToLowerInvariant(), port, GameText.World(parts.ElementAtOrDefault(1) ?? "")));
            else
                errors.Add($"expected host:port, got \"{line}\"");
        }
        return known.DistinctBy(k => (k.Host, k.Port)).ToList();
    }

    /// ip or ip:port per line.
    public static HashSet<string> ParseBlocked(IEnumerable<string> lines, List<string> errors)
    {
        var blocked = new HashSet<string>();
        foreach (var line in Entries(lines))
        {
            if (IPEndPoint.TryParse(line, out var endpoint))
                blocked.Add(endpoint.Port == 0 ? endpoint.Address.ToString() : endpoint.ToString());
            else
                errors.Add($"expected ip or ip:port, got \"{line}\"");
        }
        return blocked;
    }

    /// Maps each known server's IPv4 endpoint to its line and world.
    public static async Task<Dictionary<IPEndPoint, KnownServer>> ResolveAsync(
        IEnumerable<(string Host, ushort Port, string World)> known, List<string> errors, CancellationToken stop)
    {
        var resolved = new Dictionary<IPEndPoint, KnownServer>();
        foreach (var (host, port, world) in known)
        {
            try
            {
                var address = IPAddress.TryParse(host, out var literal)
                    ? literal
                    : (await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, stop)).First();
                resolved.TryAdd(new IPEndPoint(address, port), new KnownServer($"{host}:{port}", world));
            }
            catch (Exception e) when (e is SocketException or InvalidOperationException)
            {
                errors.Add($"{host}:{port} didn't resolve");
            }
        }
        return resolved;
    }

    private static IEnumerable<string> Entries(IEnumerable<string> lines) =>
        lines.Select(line => line.Split('#')[0].Trim()).Where(line => line.Length > 0);
}
