using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Nwn2MasterServer.Tracking;

/// Keeps listed servers in a JSON file so a restart doesn't lose the ones that checked in.
public sealed class ServerStore(IOptions<MasterOptions> options, ILogger<ServerStore> log)
{
    /// Also how mirrors exchange the list.
    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new EndpointConverter() } };
    private readonly string _path = MasterOptions.Resolve(options.Value.StateFile);

    public List<ServerState> Load()
    {
        try
        {
            return File.Exists(_path) ? JsonSerializer.Deserialize<List<ServerState>>(File.ReadAllText(_path), Json) ?? [] : [];
        }
        catch (Exception e) when (e is JsonException or IOException or FormatException)
        {
            log.LogWarning("Couldn't read {File} ({Error}); starting from the known list.", _path, e.Message);
            return [];
        }
    }

    public void Save(List<ServerState> servers)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(servers, Json));
            File.Move(_path + ".tmp", _path, overwrite: true);
        }
        catch (IOException e)
        {
            log.LogError("Couldn't save {File}: {Error}", _path, e.Message);
        }
    }

    private sealed class EndpointConverter : JsonConverter<IPEndPoint>
    {
        public override IPEndPoint Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            IPEndPoint.Parse(reader.GetString() ?? "");

        public override void Write(Utf8JsonWriter writer, IPEndPoint value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString());
    }
}
