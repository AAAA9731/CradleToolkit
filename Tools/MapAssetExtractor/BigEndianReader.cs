using System;
using System.Text;

namespace CradleToolkit.Tools.MapAssetExtractor;

/// <summary>Big-endian reader matching the field formats of the game's ByteReader.</summary>
internal sealed class BigEndianReader
{
    private readonly byte[] _data;

    public BigEndianReader(byte[] data)
    {
        _data = data;
    }

    public int Position { get; set; }

    public byte U8() => _data[Position++];

    public sbyte I8() => (sbyte)_data[Position++];

    public ushort U16()
    {
        ushort v = (ushort)((_data[Position] << 8) | _data[Position + 1]);
        Position += 2;
        return v;
    }

    public short I16() => (short)U16();

    public uint U32()
    {
        uint v = ((uint)_data[Position] << 24) | ((uint)_data[Position + 1] << 16)
            | ((uint)_data[Position + 2] << 8) | _data[Position + 3];
        Position += 4;
        return v;
    }

    public double F64()
    {
        ulong hi = U32();
        ulong lo = U32();
        return BitConverter.Int64BitsToDouble((long)((hi << 32) | lo));
    }

    public float F32() => BitConverter.ToSingle(BitConverter.GetBytes(U32()), 0);

    /// <summary>UTF-8 string with a u8 length prefix.</summary>
    public string Pascal() => ReadUtf8(U8());

    /// <summary>UTF-8 string with a u16 length prefix.</summary>
    public string Str16() => ReadUtf8(U16());

    public void Skip(int count) => Position += count;

    public byte[] Bytes(int count)
    {
        var result = new byte[count];
        Array.Copy(_data, Position, result, 0, count);
        Position += count;
        return result;
    }

    /// <summary>Sub-block with a u32 length prefix; returns a new reader starting at its contents.</summary>
    public BigEndianReader Sub() => new BigEndianReader(Bytes((int)U32()));

    private string ReadUtf8(int count)
    {
        string s = Encoding.UTF8.GetString(_data, Position, count);
        Position += count;
        return s;
    }
}
