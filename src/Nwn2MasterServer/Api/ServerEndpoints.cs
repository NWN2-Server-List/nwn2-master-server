// The HTTP API (docs/API.md). Server text is passed on exactly as the server sent it.

using System.Globalization;
using Nwn2MasterServer.Protocol;
using Nwn2MasterServer.Tracking;

namespace Nwn2MasterServer.Api;

public sealed record PlayersDto(int Active, int Max);
public sealed record LevelsDto(int Min, int Max);

public sealed record ServerDto(
    string Address,
    string Ip,
    string Name,
    string Module,
    string ServerDescription,
    string ModuleDescription,
    string ModuleUrl,
    string PwcUrl,
    string DiscordUrl,
    string Edition,
    string World,
    string InstanceId,
    bool Online,
    DateTimeOffset? LastSeen,
    PlayersDto Players,
    LevelsDto Levels,
    string Pvp,
    int GameType,
    string GameTypeName,
    int Build,
    int ExpansionsMask,
    bool Password,
    bool LocalVault,
    bool OneParty,
    bool PlayerPause,
    bool Elc,
    bool Ilr);

public sealed record ServerListDto(int ApiVersion, DateTimeOffset GeneratedAt, string Product, List<ServerDto> Servers);
public sealed record StatsDto(int ServersOnline, int PlayersOnline, DateTimeOffset GeneratedAt);
public sealed record HistoryRangeDto(DateTimeOffset Start, int StepSeconds, int?[] Players);

public sealed record HistoryDto(int ApiVersion, DateTimeOffset GeneratedAt, string Server, string World,
    HistoryRangeDto Day, HistoryRangeDto Month);

public static class ServerEndpoints
{
    /// gamespyrooms.2da rows, named from dialog.tlk.
    private static readonly string[] GameTypes =
    [
        "Action", "Story", "Story lite", "Role Play", "Team", "Melee", "Arena",
        "Social", "Alternative", "PW Action", "PW Story", "Solo", "Tech Support",
    ];

    private static readonly string[] PvpLevels = ["none", "party", "full"];

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/v1/servers", (ServerTracker tracker, TimeProvider time, string? online, string? q) =>
            new ServerListDto(1, time.GetUtcNow(), "nwn2", tracker.Snapshot()
                .Where(s => (s.Online || online == "0") && Matches(s, q))
                .OrderByDescending(s => s.Online)
                .ThenByDescending(s => s.Info!.ActivePlayers)
                .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .Select(ToDto)
                .ToList()));

        app.MapGet("/api/v1/servers/{address}", (ServerTracker tracker, string address) =>
            tracker.Snapshot().FirstOrDefault(s => Is(s, address)) is { } server ? Results.Ok(ToDto(server)) : Results.NotFound());

        app.MapGet("/api/v1/stats", (ServerTracker tracker, TimeProvider time) =>
        {
            var online = tracker.Snapshot().Where(s => s.Online).ToList();
            return new StatsDto(online.Count, online.Sum(s => s.Info!.ActivePlayers), time.GetUtcNow());
        });

        // Players over time: one server's, one world's, or with neither the whole list's.
        app.MapGet("/api/v1/history", (ServerTracker tracker, PlayerHistory history, TimeProvider time, string? server,
            string? world) =>
        {
            // A server gone from the list is found by the address it was listed at.
            var listed = server is null ? null : tracker.Snapshot().FirstOrDefault(s => Is(s, server));
            var key = listed is not null ? history.KeyOf(listed)
                : server is not null ? PlayerHistory.AddressKey(server)
                : world is not null ? PlayerHistory.WorldKey(world)
                : PlayerHistory.Everyone;
            return key is not null && history.Read(key) is { } found
                ? Results.Ok(new HistoryDto(1, time.GetUtcNow(), listed?.Address ?? server?.Trim() ?? "",
                    server is null && world is not null ? world.Trim() : "", ToDto(found.Day), ToDto(found.Month)))
                : Results.NotFound();
        });

        // Everything another mirror needs to take in this one's list.
        app.MapGet("/api/v1/state", (ServerTracker tracker) => Results.Json(tracker.Snapshot(), ServerStore.Json));

        // NWNList Scry's paths and shapes: online servers only, every value a string.
        app.MapGet("/products", () => new[] { "NWN2" });
        app.MapGet("/servers/NWN2", (ServerTracker tracker) => tracker.Snapshot().Where(s => s.Online).Select(ToScry));
        app.MapGet("/count/NWN2", (ServerTracker tracker) =>
            new[] { Text(tracker.Snapshot().Where(s => s.Online).Sum(s => s.Info!.ActivePlayers)) });
    }

    public static ServerDto ToDto(ServerState s)
    {
        var (i, d) = (s.Info!, s.Details);
        return new ServerDto(
            Address: s.Address,
            Ip: s.Endpoint.Address.ToString(),
            Name: s.Name,
            Module: i.ModuleName,
            ServerDescription: d?.ServerDescription ?? "",
            ModuleDescription: d?.ModuleDescription ?? "",
            ModuleUrl: d?.ModuleUrl ?? "",
            PwcUrl: d?.PwcUrl ?? "",
            DiscordUrl: DiscordUrl(s),
            Edition: Edition(s),
            World: World(s),
            InstanceId: s.Report?.InstanceId ?? "",
            Online: s.Online,
            LastSeen: s.LastSeen,
            Players: new PlayersDto(s.Online ? i.ActivePlayers : 0, i.MaxPlayers),
            Levels: new LevelsDto(i.MinLevel, i.MaxLevel),
            Pvp: PvpLevels.ElementAtOrDefault(i.PvpLevel) ?? "",
            GameType: d?.GameType ?? 0,
            GameTypeName: d is null ? "" : GameTypes.ElementAtOrDefault(d.GameType) ?? "",
            Build: i.Build,
            ExpansionsMask: i.ExpansionsMask,
            Password: i.HasPassword,
            LocalVault: i.LocalVault,
            OneParty: i.OnePartyOnly,
            PlayerPause: i.PlayerPause,
            Elc: i.Elc,
            Ilr: i.Ilr);
    }

    /// A step without a sample is null.
    public static HistoryRangeDto ToDto(PlayerHistory.Range range) =>
        new(DateTimeOffset.FromUnixTimeSeconds(range.Start), range.Step,
            [.. range.Peaks.Select(p => p == PlayerHistory.None ? (int?)null : p)]);

    /// Skywing's game_servers column names, as Scry served them.
    public static Dictionary<string, string> ToScry(ServerState s)
    {
        var (i, d) = (s.Info!, s.Details);
        return new()
        {
            ["server_name"] = s.Name,
            ["server_address"] = s.Endpoint.ToString(),
            ["online"] = Text(s.Online),
            ["last_heartbeat"] = (s.LastSeen ?? s.FirstSeen).UtcDateTime.ToString("s", CultureInfo.InvariantCulture),
            ["active_player_count"] = Text(i.ActivePlayers),
            ["maximum_player_count"] = Text(i.MaxPlayers),
            ["module_name"] = i.ModuleName,
            ["module_description"] = d?.ModuleDescription ?? "",
            ["module_url"] = d?.ModuleUrl ?? "",
            ["server_description"] = d?.ServerDescription ?? "",
            ["pwc_url"] = d?.PwcUrl ?? "",
            ["game_type"] = Text(d?.GameType ?? 0),
            ["build_number"] = Text(i.Build),
            ["minimum_level"] = Text(i.MinLevel),
            ["maximum_level"] = Text(i.MaxLevel),
            ["pvp_level"] = Text(i.PvpLevel),
            ["password_protected"] = Text(i.HasPassword),
            ["local_vault"] = Text(i.LocalVault),
            ["player_pause"] = Text(i.PlayerPause),
            ["elc_enforced"] = Text(i.Elc),
            ["discord_url"] = DiscordUrl(s),
            ["edition"] = Edition(s),
            ["world"] = World(s),
            ["instance_id"] = s.Report?.InstanceId ?? "",
        };
    }

    // NWN2ServerMod reports, and it only runs on EE; xp_serverlist reports for a 1.23 server, and says so.
    private static string Edition(ServerState s) =>
        s.Report is null || s.Report.Edition == ServerReport.Edition123 ? "1.23" : "ee";

    private static string DiscordUrl(ServerState s) =>
        s.Report is { DiscordInvite: not "" } report ? "https://discord.gg/" + report.DiscordInvite : "";

    private static string World(ServerState s) => s.ShownWorld;


    private static bool Is(ServerState s, string address) =>
        s.Address.Equals(address, StringComparison.OrdinalIgnoreCase) || s.Endpoint.ToString() == address;

    private static bool Matches(ServerState s, string? q) =>
        string.IsNullOrWhiteSpace(q) || new[] { s.Name, s.Info!.ModuleName, s.Address, s.Endpoint.ToString(), World(s) }
            .Any(text => text.Contains(q.Trim(), StringComparison.OrdinalIgnoreCase));

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
    private static string Text(bool value) => value ? "true" : "false";
}
