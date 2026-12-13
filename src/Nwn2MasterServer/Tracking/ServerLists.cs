using System.Net;
using System.Net.Sockets;

namespace Nwn2MasterServer.Tracking;

/// Reads the lists in the data folder. Text after # is a comment; bad lines go to errors.
public static class ServerLists
{
    /// host:port per line.
    public static List<(string Host, ushort Port)> ParseKnown(IEnumerable<string> lines, List<string> errors)
    {
        var known = new List<(string, ushort)>();
        foreach (var line in Entries(lines))
        {
            var colon = line.LastIndexOf(':');
            if (colon > 0 && ushort.TryParse(line[(colon + 1)..], out var port) && port != 0)
                known.Add((line[..colon].ToLowerInvariant(), port));
            else
                errors.Add($"expected host:port, got \"{line}\"");
        }
        return known.Distinct().ToList();
    }

    /// ip, ip:port or a range such as 192.0.2.0/24 per line.
    public static BlockedList ParseBlocked(IEnumerable<string> lines, List<string> errors)
    {
        var blocked = new BlockedList();
        foreach (var line in Entries(lines))
        {
            if (IPEndPoint.TryParse(line, out var endpoint))
                blocked.Entries.Add(endpoint.Port == 0 ? endpoint.Address.ToString() : endpoint.ToString());
            else if (IPNetwork.TryParse(line, out var range))
                blocked.Ranges.Add(range);
            else
                errors.Add($"expected ip, ip:port or a range such as 192.0.2.0/24, got \"{line}\"");
        }
        return blocked;
    }

    /// Maps each known server's IPv4 endpoint to its line.
    public static async Task<Dictionary<IPEndPoint, string>> ResolveAsync(
        IEnumerable<(string Host, ushort Port)> known, List<string> errors, CancellationToken stop)
    {
        var resolved = new Dictionary<IPEndPoint, string>();
        foreach (var (host, port) in known)
        {
            try
            {
                var address = IPAddress.TryParse(host, out var literal)
                    ? literal
                    : (await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, stop)).First();
                resolved.TryAdd(new IPEndPoint(address, port), $"{host}:{port}");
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

/// The blocked list: ip and ip:port as text, and ranges.
public sealed class BlockedList
{
    public HashSet<string> Entries { get; } = [];
    public List<IPNetwork> Ranges { get; } = [];

    public bool Contains(IPEndPoint endpoint) =>
        Entries.Contains(endpoint.Address.ToString()) || Entries.Contains(endpoint.ToString())
        || Ranges.Any(range => range.Contains(endpoint.Address));
}
