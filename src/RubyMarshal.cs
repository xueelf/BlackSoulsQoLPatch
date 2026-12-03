namespace OptionsPatch;

// The offsets let an update replace a string body while preserving its Marshal encoding metadata.
internal sealed record MarshalString(int LengthOffset, ArraySegment<byte> Bytes)
{
    public int End => Bytes.Offset + Bytes.Count;
}

internal sealed class MarshalReader(byte[] data)
{
    private int symbolCount;

    public int Position { get; private set; }

    private byte ReadByte()
    {
        if (Position >= data.Length)
        {
            throw new EndOfStreamException("Unexpected end of Marshal data.");
        }
        return data[Position++];
    }

    public ArraySegment<byte> ReadBytes(int count)
    {
        if (count < 0 || count > data.Length - Position)
        {
            throw new EndOfStreamException("Unexpected end of Marshal data.");
        }
        var bytes = new ArraySegment<byte>(data, Position, count);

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

        if (header < -4)
        {
            return header + 5;
        }

        // The prefix supplies the sign, even if the top payload byte has its high bit clear.
        int value = header < 0 ? -1 : 0;
        ReadOnlySpan<byte> bytes = ReadBytes(Math.Abs((int)header));

        for (int i = bytes.Length - 1; i >= 0; i--)
        {
            value = (value << 8) | bytes[i];
        }
        return value;
    }

    public object? ReadValue(int depth = 0)
    {
        // A scripts file normally needs just an entry array and its wrapped strings.
        if (depth > 32)
        {
            throw new InvalidDataException("Excessive nesting in Scripts.rvdata2.");
        }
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
                int start = Position;

                return new MarshalString(start, ReadBytes(ReadFixnum()));

            case ':':
                ReadBytes(ReadFixnum());
                symbolCount++;
                return null;

            case ';':
                int symbolIndex = ReadFixnum();

                if (symbolIndex < 0 || symbolIndex >= symbolCount)
                {
                    throw new InvalidDataException($"Invalid Marshal symbol link index: {symbolIndex}");
                }
                return null;

            case '[':
                int count = ReadFixnum();

                if (count < 0 || count > data.Length - Position)
                {
                    throw new InvalidDataException($"Invalid Marshal array length: {count}");
                }
                var items = new List<object?>();

                for (int i = 0; i < count; i++)
                {
                    items.Add(ReadValue(depth + 1));
                }
                return items;

            case 'I':
                object? value = ReadValue(depth + 1);
                int ivars = ReadFixnum();

                if (ivars < 0 || ivars > (data.Length - Position) / 2)
                {
                    throw new InvalidDataException($"Invalid Marshal ivar count: {ivars}");
                }

                for (int i = 0; i < ivars; i++)
                {
                    ReadValue(depth + 1);
                    ReadValue(depth + 1);
                }
                return value;

            // Other valid Ruby 1.9 Marshal tags may occur in a file this patcher cannot edit.
            case 'e' or 'C' or 'o' or 'd' or 'u' or 'U' or 'f' or 'l' or '/' or
                 '{' or '}' or 'S' or 'M' or 'c' or 'm' or '@':
                throw new NotSupportedException($"Unsupported Marshal type 0x{type:X2}.");
            default:
                throw new InvalidDataException($"Invalid Marshal type 0x{type:X2}.");
        }
    }
}

internal static class MarshalWriter
{
    public static void WriteFixnum(Stream output, int value)
    {
        if (value >= -123 && value <= 122)
        {
            int prefix = value == 0 ? 0 : value + Math.Sign(value) * 5;

            output.WriteByte(unchecked((byte)prefix));
            return;
        }
        Span<byte> bytes = stackalloc byte[4];
        int count = 0;
        int remaining = value;
        int signExtension = value < 0 ? -1 : 0;

        do
        {
            bytes[count++] = unchecked((byte)remaining);
            remaining >>= 8;
        }
        while (remaining != signExtension);

        output.WriteByte(unchecked((byte)(value < 0 ? -count : count)));
        output.Write(bytes[..count]);
    }

    public static void WriteStringBody(Stream output, ReadOnlySpan<byte> bytes)
    {
        WriteFixnum(output, bytes.Length);
        output.Write(bytes);
    }
}
