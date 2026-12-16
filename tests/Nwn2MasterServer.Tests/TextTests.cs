// Text a server sends, and the alerts that quote it.

using System.Text;
using System.Text.Json;
using Nwn2MasterServer.Api;
using Nwn2MasterServer.Protocol;
using static Nwn2MasterServer.Tests.Checks;
using static Nwn2MasterServer.Tests.Fakes;

namespace Nwn2MasterServer.Tests;

public static class TextTests
{
    public static void Run()
    {
        ADescriptionIsCutTo8192Bytes();
        ALongAlertDoesntHoldUpTheRest();
        OnlyEdition123KeepsAReportingServer123();
        AReportsInstanceIdIsInBothLists();
    }

    // A BNDR text can fill a datagram; 8192 bytes of it are kept (GOAT's MaxTextBytes), cut between characters.
    private static void ADescriptionIsCutTo8192Bytes()
    {
        var long1 = Details(new string('a', 60000), "Short");
        var bytes = Encoding.UTF8.GetByteCount(long1?.ServerDescription ?? "");
        Check(bytes == 8192 && long1?.ModuleDescription == "Short",
            $"a 60000-byte description was kept as {bytes} bytes");

        // 8190 bytes, then a 4-byte character that doesn't fit whole.
        var long2 = Details(new string('a', 8190) + "\U0001F600tail", "");
        Check(long2?.ServerDescription == new string('a', 8190),
            $"a character past 8192 bytes was kept or split: {long2?.ServerDescription.Length} UTF-16 units");
    }

    private static ServerDetails? Details(string serverDescription, string moduleDescription) =>
        Messages.ParseDetails([.. "BNDR"u8, .. Word(5121), .. Str32(serverDescription), .. Str32(moduleDescription),
            .. Str32("1765"), .. Word(9), .. Str32("https://example.org"), .. Str32("")]);

    // An alert too long for one Discord message is cut, so the ones after it are still posted.
    private static void ALongAlertDoesntHoldUpTheRest()
    {
        var alerts = Alerts(new Clock(), "http://127.0.0.1:9/not-sent"); // the service isn't started, so nothing is
        alerts.Post(new string('x', 3000));
        alerts.Post("The next alert.");
        var (first, second) = (alerts.TakeMessage(), alerts.TakeMessage()); // two posts, 10 s apart
        Check(first.Length is > 0 and <= 2000 && second == "The next alert.\n",
            $"after a 3000-character alert, the messages to post were {first.Length} and {second.Length} characters");
    }

    // A report keeps a server 1.23 only when it states edition 1.23, as xp_serverlist's does. NWN2ServerMod's states
    // none and makes the server EE, as before.
    private static void OnlyEdition123KeepsAReportingServer123()
    {
        var editions = string.Join(" ",
            new[] { ("edition", "1.23"), ("edition", " 1.23 "), ("edition", "ee"), ("discord", "abc") }
                .Select(pair => EditionOf(pair.Item1, pair.Item2)));
        Check(editions == "1.23 1.23 ee ee", $"reports of edition 1.23 (twice), ee and none gave {editions}");
    }

    // NWN2ServerMod's instance_id names one server of a world whose addresses and ports change (Legends' load
    // balancer, 2026-12-16), so a list can follow it. Both lists give it: /api/v1/servers and /servers/NWN2.
    private static void AReportsInstanceIdIsInBothLists()
    {
        const string Guid = "3f2a9c1e-77b0-4c1a-9d1e-0a6b5c4d3e2f";
        var given = new[] { "legends-eleden-1", $" {Guid} ", "two words", new string('a', 65), "" };
        var kept = string.Join(" | ", given.Select(InstanceIdOf));
        Check(kept == $"legends-eleden-1 legends-eleden-1 | {Guid} {Guid} |   |   |  ",
            $"reports' instance_id, as the API and /servers/NWN2 give it: {kept}");
    }

    private static string InstanceIdOf(string value)
    {
        var report = Messages.ParseReport(
            [.. "BMRP"u8, .. new byte[Messages.TokenLength], .. Word(5121), .. Str8("instance_id"), .. Str8(value)]);
        var state = Peers(At("203.0.113.10", 5121), DateTimeOffset.UnixEpoch, "A server")
            with { Report = report?.Report };
        var json = JsonSerializer.SerializeToElement(ServerEndpoints.ToDto(state),
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower });
        var api = json.TryGetProperty("instance_id", out var id) ? id.GetString() : "(none)";
        var scry = ServerEndpoints.ToScry(state).GetValueOrDefault("instance_id", "(none)");
        return $"{api} {scry}";
    }

    private static string EditionOf(string key, string value)
    {
        var report = Messages.ParseReport(
            [.. "BMRP"u8, .. new byte[Messages.TokenLength], .. Word(5121), .. Str8(key), .. Str8(value)]);
        var state = Peers(At("203.0.113.10", 5121), DateTimeOffset.UnixEpoch, "A server") with { Report = report?.Report };
        return ServerEndpoints.ToDto(state).Edition;
    }
}
