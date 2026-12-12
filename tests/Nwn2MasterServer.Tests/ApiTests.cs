using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Nwn2MasterServer.Api;
using Nwn2MasterServer.Protocol;
using Nwn2MasterServer.Tracking;

namespace Nwn2MasterServer.Tests;

public class ApiTests
{
    private static readonly ServerState State = new()
    {
        Endpoint = IPEndPoint.Parse("203.0.113.10:5121"),
        ListedAs = "pw.example:5121",
        Name = "A Server",
        Info = new ServerInfo(5121, true, 1, 30, 4, 60, false, 2, false, false, true, false, 3, "Module", 1765),
        Details = new ServerDetails("Server text", "Module text", 3, "www.example.org", ""),
        Online = true,
        FirstSeen = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
        LastSeen = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
    };

    [Fact]
    public void Server_json_has_the_documented_shape()
    {
        var json = JsonSerializer.Serialize(ServerEndpoints.ToDto(State),
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower });

        Assert.Contains("\"address\":\"pw.example:5121\",\"ip\":\"203.0.113.10\",\"name\":\"A Server\",\"module\":\"Module\"", json);
        Assert.Contains("\"players\":{\"active\":4,\"max\":60},\"levels\":{\"min\":1,\"max\":30},\"pvp\":\"full\"", json);
        Assert.Contains("\"game_type\":3,\"game_type_name\":\"Role Play\",\"build\":1765,\"expansions_mask\":3", json);
        Assert.Contains("\"password\":true,\"local_vault\":false,\"one_party\":false,\"player_pause\":false,\"elc\":true,\"ilr\":false", json);
    }

    [Fact]
    public void An_offline_server_reports_no_players() =>
        Assert.Equal(0, ServerEndpoints.ToDto(State with { Online = false }).Players.Active);

    [Fact]
    public void Scry_row_has_scrys_keys_and_string_values()
    {
        var row = ServerEndpoints.ToScry(State);

        Assert.Equal(
        [
            "active_player_count", "build_number", "elc_enforced", "game_type", "last_heartbeat", "local_vault",
            "maximum_level", "maximum_player_count", "minimum_level", "module_description", "module_name",
            "module_url", "online", "password_protected", "player_pause", "pvp_level", "pwc_url", "server_address",
            "server_description", "server_name",
        ], row.Keys.Order());
        Assert.Equal(("203.0.113.10:5121", "4", "true", "2026-01-02T03:04:05"),
            (row["server_address"], row["active_player_count"], row["password_protected"], row["last_heartbeat"]));
    }

    [Fact]
    public void State_file_round_trips()
    {
        var file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName(), "servers.json");
        var store = new ServerStore(Options.Create(new MasterOptions { StateFile = file }), NullLogger<ServerStore>.Instance);
        try
        {
            Assert.Empty(store.Load());
            store.Save([State]);

            Assert.Equal(State, Assert.Single(store.Load()));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
        }
    }
}
