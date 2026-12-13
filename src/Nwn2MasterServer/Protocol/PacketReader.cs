using System.Buffers.Binary;

namespace Nwn2MasterServer.Protocol;

/// Reads a packet's little-endian fields. A short packet clears Ok instead of throwing.
public ref struct PacketReader(ReadOnlySpan<byte> packet)
{
    private ReadOnlySpan<byte> _rest = packet.Length >= 4 ? packet[4..] : default; // past the tag

    public bool Ok { get; private set; } = packet.Length >= 4;
    public bool More => _rest.Length > 0;

    public byte Byte() => Take(1) is [var b] ? b : (byte)0;
    public ushort UInt16() => Take(2) is { Length: 2 } s ? BinaryPrimitives.ReadUInt16LittleEndian(s) : (ushort)0;
    public uint UInt32() => Take(4) is { Length: 4 } s ? BinaryPrimitives.ReadUInt32LittleEndian(s) : 0;

    public ReadOnlySpan<byte> Bytes(int count) => Take(count);

    /// A string with a 1-byte length.
    public string Str8() => GameText.Decode(Take(Byte()));

    /// A string with a 4-byte length, cut to GameText.MaxBytes.
    public string Str32() => GameText.Cut(GameText.Decode(Take((int)Math.Min(UInt32(), int.MaxValue))));

    private ReadOnlySpan<byte> Take(int count)
    {
        if (count > _rest.Length)
        {
            Ok = false;
            _rest = default;
            return default;
        }
        var taken = _rest[..count];
        _rest = _rest[count..];
        return taken;
    }
}
