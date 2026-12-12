using System.Net;
using System.Text.Json.Serialization;
using Nwn2MasterServer.Protocol;

namespace Nwn2MasterServer.Tracking;

/// What the master knows about one server. Data NWN2ServerMod reports later goes here as
/// another nullable record.
public sealed record ServerState
{
    public required IPEndPoint Endpoint { get; init; }

    /// Its line in the known-servers file (play.example.org:5121), if it has one.
    public string? ListedAs { get; init; }

    public string Name { get; init; } = "";
    public ServerInfo? Info { get; init; }
    public ServerDetails? Details { get; init; }

    public bool Online { get; init; }
    public DateTimeOffset FirstSeen { get; init; }
    public DateTimeOffset? LastSeen { get; init; }

    /// Listed once it has answered BNXR, as on Skywing's master.
    [JsonIgnore] public bool Listed => Info is not null;

    /// What players connect to.
    [JsonIgnore] public string Address => ListedAs ?? Endpoint.ToString();
}
