using System.Net;
using System.Text.Json.Serialization;
using Nwn2MasterServer.Protocol;

namespace Nwn2MasterServer.Tracking;

/// What the master knows about one server.
public sealed record ServerState
{
    public required IPEndPoint Endpoint { get; init; }

    /// Its line in the known-servers file (play.example.org:5121), if it has one.
    public string? ListedAs { get; init; }

    /// The world that file gives it. A server that reports can name its own, in Report.
    public string World { get; init; } = "";

    public string Name { get; init; } = "";
    public ServerInfo? Info { get; init; }
    public ServerDetails? Details { get; init; }

    /// Set while the server reports: NWN2ServerMod, which makes it EE, or xp_serverlist on 1.23. More reported data goes
    /// in this record.
    public ServerReport? Report { get; init; }

    public bool Online { get; init; }
    public DateTimeOffset FirstSeen { get; init; }
    public DateTimeOffset? LastSeen { get; init; }

    /// Listed once it has answered BNXR, as on Skywing's master.
    [JsonIgnore] public bool Listed => Info is not null;

    /// The world it is shown under. The known-servers file's world wins, so a wrong name can be corrected there.
    [JsonIgnore] public string ShownWorld => World is not "" ? World : Report?.World ?? "";

    /// What players connect to.
    [JsonIgnore] public string Address => ListedAs ?? Endpoint.ToString();
}
