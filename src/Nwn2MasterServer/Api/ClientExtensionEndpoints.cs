// Skywing's NWNMasterServerAPI: the SOAP service his Client Extension fills the 1.23 client's in-game server browser
// from. Its host is gone, so the ClientExtension.hdl in client-extension/, pointed here, shows this list instead. Only
// the five calls the Client Extension 1.0.0.32 makes are answered, with the fields it reads.

using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Nwn2MasterServer.Tracking;

namespace Nwn2MasterServer.Api;

public static class ClientExtensionEndpoints
{
    /// Skywing's path, so a patched hdl only needs a new host.
    public const string Path = "/NWNMasterServerAPI/NWNMasterServerAPI.svc/ASMX";

    private static readonly XNamespace Soap = "http://schemas.xmlsoap.org/soap/envelope/";
    private static readonly XNamespace Api = "http://api.mst.valhallalegends.com/NWNMasterServerAPI";
    private static readonly XNamespace Nwn = "http://schemas.datacontract.org/2004/07/NWN";

    // A call is a few hundred characters.
    private static readonly XmlReaderSettings Reading = new()
    {
        Async = true,
        DtdProcessing = DtdProcessing.Prohibit,
        MaxCharactersInDocument = 16 * 1024,
    };

    /// What each call's <Call>Result holds, or null for a call that can't be answered.
    private static readonly Dictionary<string, Func<XElement, List<ServerState>, object?>> Answers = new()
    {
        ["LookupServerByGameTypeClientExtension"] = ServerList,
        ["GetClientExtensionUpdate"] = (_, _) => NoUpdate(),
        ["GetOnlineUserCount"] = (_, servers) =>
            XmlConvert.ToString(servers.Where(s => s.Online).Sum(s => s.Info!.ActivePlayers)),
        // Taken and dropped: the master keeps no statistics, and lists a server only from a check-in or the known list.
        ["IncrementStatistic"] = (_, _) => "0",
        ["RegisterPendingServers"] = (_, _) => "0",
    };

    public static void Map(WebApplication app) =>
        app.MapPost(Path, async (HttpRequest request, ServerTracker tracker) =>
        {
            var call = await ReadCall(request);
            if (call is null || call.Name.Namespace != Api || !Answers.TryGetValue(call.Name.LocalName, out var answer))
                return Results.BadRequest();
            var result = answer(call, tracker.Snapshot());
            return result is null ? Results.BadRequest() : Reply(call.Name.LocalName, result);
        });

    /// The call in the request's SOAP body, or null if there isn't one.
    private static async Task<XElement?> ReadCall(HttpRequest request)
    {
        try
        {
            using var reader = XmlReader.Create(request.Body, Reading);
            var envelope = await XDocument.LoadAsync(reader, LoadOptions.None, request.HttpContext.RequestAborted);
            return envelope.Root?.Element(Soap + "Body")?.Elements().FirstOrDefault();
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <Call>Response holding <Call>Result, in a SOAP 1.1 envelope, as Skywing's WCF service (basicHttpBinding) wrote it.
    private static IResult Reply(string call, object result)
    {
        var response = new XElement(Api + (call + "Response"), new XAttribute("xmlns", Api.NamespaceName),
            new XElement(Api + (call + "Result"), new XAttribute(XNamespace.Xmlns + "a", Nwn.NamespaceName), result));
        var envelope = new XElement(Soap + "Envelope", new XAttribute(XNamespace.Xmlns + "s", Soap.NamespaceName),
            new XElement(Soap + "Body", response));
        return Results.Text(envelope.ToString(SaveOptions.DisableFormatting), "text/xml; charset=utf-8");
    }

    /// The asked game type's online servers, EE ones too: the 1.23 client joins them.
    private static object? ServerList(XElement call, List<ServerState> servers)
    {
        var asked = call.Element(Api + "GameType")?.Value;
        if (!uint.TryParse(asked, NumberStyles.None, CultureInfo.InvariantCulture, out var gameType))
            return null;
        return servers
            .Where(s => s.Online && s.Details?.GameType == gameType)
            .OrderByDescending(s => s.Info!.ActivePlayers)
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .Select(ToNwGameServer)
            .ToList();
    }

    /// The fields the Client Extension reads, in the order of Skywing's schema. ServerAddress has to be ip:port: the
    /// Client Extension skips a server whose address IPAddress.Parse can't read.
    private static XElement ToNwGameServer(ServerState s)
    {
        var (i, d) = (s.Info!, s.Details!);
        return new XElement(Nwn + "NWGameServer",
            Field("ActivePlayerCount", i.ActivePlayers),
            Field("BuildNumber", i.Build),
            Field("ELCEnforced", i.Elc),
            Field("ExpansionsMask", i.ExpansionsMask),
            Field("GameType", d.GameType),
            Field("ILREnforced", i.Ilr),
            Field("LocalVault", i.LocalVault),
            Field("MaximumLevel", i.MaxLevel),
            Field("MaximumPlayerCount", i.MaxPlayers),
            Field("MinimumLevel", i.MinLevel),
            Field("ModuleDescription", d.ModuleDescription),
            Field("ModuleName", i.ModuleName),
            Field("ModuleUrl", d.ModuleUrl),
            Field("OnePartyOnly", i.OnePartyOnly),
            Field("PVPLevel", i.PvpLevel),
            Field("PWCUrl", d.PwcUrl),
            Field("PlayerPause", i.PlayerPause),
            Field("PrivateServer", i.HasPassword),
            Field("ServerAddress", s.Endpoint.ToString()),
            Field("ServerName", s.Name));
    }

    /// An update with no version, which the Client Extension takes as up to date. Empty strings, not missing ones: it
    /// takes the Length of each, and a null fails the check.
    private static List<XElement> NoUpdate() =>
        new[] { "InfoUrl", "MOTD", "UpdateDescription", "UpdateUrl", "UpdateVersion" }.Select(name => Field(name, "")).ToList();

    // Server text loses only what XML can't carry, for which the client's reader would refuse the whole list.
    private static XElement Field(string name, string text) => new(Nwn + name, string.Concat(text.Where(XmlConvert.IsXmlChar)));
    private static XElement Field(string name, int number) => new(Nwn + name, XmlConvert.ToString(number));
    private static XElement Field(string name, bool flag) => new(Nwn + name, XmlConvert.ToString(flag));
}
