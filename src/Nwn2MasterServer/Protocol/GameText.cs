using System.Text;

namespace Nwn2MasterServer.Protocol;

/// Text from a game server. Most send Windows-1252, some UTF-8, so valid UTF-8 wins.
public static class GameText
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
    private static readonly Encoding Windows1252 = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    // The most of one text that is kept, in UTF-8 bytes, as GOAT's client takes. The longest description in the list
    // was 2828 bytes (2026-12-13); a str32 can fill a datagram.
    public const int MaxBytes = 8192;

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

    /// Text cut to at most MaxBytes in UTF-8, between characters.
    public static string Cut(string text)
    {
        if (Encoding.UTF8.GetByteCount(text) <= MaxBytes)
            return text;
        var (bytes, length) = (0, 0);
        foreach (var rune in text.EnumerateRunes())
        {
            if (bytes + rune.Utf8SequenceLength > MaxBytes)
                break;
            bytes += rune.Utf8SequenceLength;
            length += rune.Utf16SequenceLength;
        }
        return text[..length];
    }

    /// A world's name as it is shown: one line of at most 64 characters, quotes around it dropped.
    public static string World(string text)
    {
        var name = new string(text.Where(c => !char.IsControl(c)).ToArray()).Trim().Trim('"').Trim();
        return name.Length > 64 ? name[..64].TrimEnd() : name;
    }
}
