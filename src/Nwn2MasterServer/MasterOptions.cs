namespace Nwn2MasterServer;

/// The "Master" section of appsettings.json.
public sealed class MasterOptions
{
    public string BindAddress { get; set; } = "0.0.0.0";
    public int Port { get; set; } = 6121;
    public string KnownServersFile { get; set; } = "data/known-servers.txt";
    public string BlockedFile { get; set; } = "data/blocked.txt";
    public string StateFile { get; set; } = "state/servers.json";

    /// Where players over time are kept (docs/API.md, History).
    public string HistoryFile { get; set; } = "state/history.json";

    /// This host's public address, IP or name. A game server on the master's own network checks in
    /// from a private address; with this set it is listed under the public one instead.
    public string PublicAddress { get; set; } = "";

    /// Other mirrors, whose lists are read every 30 seconds for servers to ask, so a server that checks in with any of
    /// them is listed here too once it answers this mirror.
    public string[] Follow { get; set; } = [];

    /// Where to fetch known-servers.txt and blocked.txt from instead of the files here, such as
    /// this repository's data folder, so a merged pull request reaches every mirror.
    public string ListsUrl { get; set; } = "";

    /// A Discord webhook that alerts are posted to as well as logged.
    public string AlertWebhook { get; set; } = "";

    /// Relative paths are from the program's folder.
    public static string Resolve(string path) => Path.Combine(AppContext.BaseDirectory, path);
}
