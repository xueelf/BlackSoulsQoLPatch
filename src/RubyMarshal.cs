using System.Text;

namespace OptionsPatch;

internal sealed class MarshalReader
{
    private readonly byte[] data;
    private int symbolCount;
    public int Position { get; private set; }

    public MarshalReader(byte[] data)
    {
        this.data = data;
    }

    private byte ReadByte()
    {
        if (Position >= data.Length)
        {
            throw new EndOfStreamException("Unexpected end of Marshal data.");
        }

        return data[Position++];
    }

    public byte[] ReadBytes(int count)
    {
        if (count < 0 || count > data.Length - Position)
        {
            throw new EndOfStreamException("Unexpected end of Marshal data.");
        }

        byte[] bytes = new byte[count];
        Buffer.BlockCopy(data, Position, bytes, 0, count);
        Position += count;

        return bytes;
    }

    public int ReadFixnum()
    {
        sbyte header = unchecked((sbyte)ReadByte());

        if (header == 0)
        {
            return 0;
        }

        if (header > 4)
        {
            return header - 5;
        }

        if (header > 0)
        {
            return ReadLittleEndian(header);
        }

        if (header < -4)
        {
            return header + 5;
        }

        // The negative length prefix supplies the sign, so fill the high bits with ones.
        int byteCount = -header;
        int value = ReadLittleEndian(byteCount);
        if (byteCount < 4)
        {
            value |= -1 << (8 * byteCount);
        }
        return value;
    }

    private int ReadLittleEndian(int byteCount)
    {
        int value = 0;

        for (int i = 0; i < byteCount; i++)
        {
            value |= ReadByte() << (8 * i);
        }

        return value;
    }

    public object? ReadValue()
    {
        byte type = ReadByte();

        switch ((char)type)
        {
            case '0':
                return null;
            case 'T':
                return true;
            case 'F':
                return false;
            case 'i':
                return ReadFixnum();
            case '"':
                return ReadStringBody();
            case ':':
                ReadSymbol();
                return null;
            case ';':
                int symbolIndex = ReadFixnum();
                if (symbolIndex < 0 || symbolIndex >= symbolCount)
                {
                    throw new InvalidDataException($"Invalid Marshal symbol link index: {symbolIndex}");
                }
                return null;
            case '[':
                return ReadArray();
            case 'I':
                return ReadIvarWrapper();
            default:
                throw new NotSupportedException($"Unsupported Marshal type 0x{type:X2}.");
        }
    }

    private void ReadSymbol()
    {
        int length = ReadFixnum();
        ReadBytes(length);
        symbolCount++;
    }

    private List<object?> ReadArray()
    {
        int count = ReadFixnum();
        if (count < 0)
        {
            throw new InvalidDataException($"Invalid Marshal array length: {count}");
        }

        var items = new List<object?>(count);
        for (int i = 0; i < count; i++)
        {
            items.Add(ReadValue());
        }

        return items;
    }

    private object ReadIvarWrapper()
    {
        object? value = ReadValue();
        int ivarCount = ReadFixnum();
        if (ivarCount < 0)
        {
            throw new InvalidDataException($"Invalid Marshal ivar count: {ivarCount}");
        }

        for (int i = 0; i < ivarCount; i++)
        {
            ReadValue();
            ReadValue();
        }

        return value ?? throw new InvalidDataException("I wrapper is empty.");
    }

    private byte[] ReadStringBody()
    {
        int length = ReadFixnum();
        return ReadBytes(length);
    }
}

internal static class MarshalWriter
{
    public static byte[] EncodeFixnum(int value)
    {
        if (value == 0)
        {
            return new byte[] { 0 };
        }

        if (value > 0 && value < 123)
        {
            return new[] { (byte)(value + 5) };
        }

        if (value < 0 && value > -124)
        {
            return new[] { unchecked((byte)(value - 5)) };
        }

        // Stop once the remaining bits are all zero (positive) or all ones (negative).
        bool negative = value < 0;
        int remaining = value;
        int length = 0;

        do
        {
            length++;
            remaining >>= 8;
        }
        while (remaining != 0 && remaining != -1);

        var bytes = new byte[length + 1];
        bytes[0] = unchecked((byte)(negative ? -length : length));

        uint bits = unchecked((uint)value);
        for (int i = 0; i < length; i++)
        {
            bytes[1 + i] = (byte)(bits >> (8 * i));
        }

        return bytes;
    }

    public static byte[] EncodeEntry(int id, string title, byte[] compressed)
    {
        using var stream = new MemoryStream();

        stream.WriteByte((byte)'[');
        stream.Write(EncodeFixnum(3));

        stream.WriteByte((byte)'i');
        stream.Write(EncodeFixnum(id));

        WriteUtf8String(stream, Encoding.UTF8.GetBytes(title));
        WriteUtf8String(stream, compressed);

        return stream.ToArray();
    }

    private static void WriteUtf8String(Stream stream, byte[] bytes)
    {
        stream.WriteByte((byte)'I');
        stream.WriteByte((byte)'"');
        stream.Write(EncodeFixnum(bytes.Length));
        stream.Write(bytes);

        // One instance variable: :E => true (UTF-8 encoding).
        stream.Write(EncodeFixnum(1));
        stream.WriteByte((byte)':');
        stream.Write(EncodeFixnum(1));
        stream.WriteByte((byte)'E');
        stream.WriteByte((byte)'T');
    }
}
