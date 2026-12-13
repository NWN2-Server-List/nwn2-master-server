namespace Nwn2MasterServer;

/// The "Master" section of appsettings.json.
public sealed class MasterOptions
{
    public string BindAddress { get; set; } = "0.0.0.0";
    public int Port { get; set; } = 6121;

    /// Each list is a file or an http(s) URL.
    public string KnownServersFile { get; set; } = "data/known-servers.txt";
    public string BlockedFile { get; set; } = "data/blocked.txt";
    public string StateFile { get; set; } = "state/servers.json";

    /// This host's public address, IP or name. A game server on the master's own network checks in
    /// from a private address; with this set it is listed under the public one instead.
    public string PublicAddress { get; set; } = "";

    /// Mirrors to copy the list from instead of polling, first that answers.
    public string[] Follow { get; set; } = [];

    /// Relative paths are from the program's folder.
    public static string Resolve(string path) => Path.Combine(AppContext.BaseDirectory, path);
}
