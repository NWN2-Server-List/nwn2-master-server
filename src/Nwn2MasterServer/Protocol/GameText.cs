using System.Text;

namespace Nwn2MasterServer.Protocol;

/// Text from a game server. Most send Windows-1252, some UTF-8, so valid UTF-8 wins.
public static class GameText
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
    private static readonly Encoding Windows1252 = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return Utf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Windows1252.GetString(bytes);
        }
    }

    /// A world's name as it is shown: one line of at most 64 characters, quotes around it dropped.
    public static string World(string text)
    {
        var name = new string(text.Where(c => !char.IsControl(c)).ToArray()).Trim().Trim('"').Trim();
        return name.Length > 64 ? name[..64].TrimEnd() : name;
    }
}
