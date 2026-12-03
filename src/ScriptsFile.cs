using System.Buffers.Text;
using System.IO.Compression;
using System.Text;

namespace OptionsPatch;

internal sealed record ScriptEntry(
    int Id,
    string Title,
    MarshalString Name,
    MarshalString Code,
    int Start);

internal sealed class ScriptsFile
{
    private static ReadOnlySpan<byte> ArrayHeader => "\x04\x08["u8;

    private readonly byte[] rawData;
    private readonly int entriesStart;
    private readonly List<ScriptEntry> entries = new();

    public IReadOnlyList<ScriptEntry> Entries => entries;

    private ScriptsFile(byte[] rawData, int entriesStart)
    {
        this.rawData = rawData;
        this.entriesStart = entriesStart;
    }

    public static ScriptsFile Read(byte[] data)
    {
        var reader = new MarshalReader(data);

        if (!reader.ReadBytes(ArrayHeader.Length).AsSpan().SequenceEqual(ArrayHeader))
        {
            throw new InvalidDataException("Not a Ruby Marshal array (Scripts.rvdata2).");
        }
        int count = reader.ReadFixnum();

        if (count < 0 || count > data.Length - reader.Position)
        {
            throw new InvalidDataException($"Invalid script entry count: {count}");
        }
        var scripts = new ScriptsFile(data, reader.Position);

        for (int i = 0; i < count; i++)
        {
            int start = reader.Position;

            if (reader.ReadValue() is not List<object?> item ||
                item is not [var rawId, MarshalString title, MarshalString code])
            {
                throw new InvalidDataException($"Invalid script entry at index {i}.");
            }
            int id = rawId switch
            {
                int number => number,
                MarshalString text when Utf8Parser.TryParse(text.Bytes.AsSpan(), out int number, out int consumed)
                    && consumed == text.Bytes.Count => number,
                _ => throw new InvalidDataException($"Invalid script ID at index {i}."),
            };

            scripts.entries.Add(new ScriptEntry(id, Encoding.UTF8.GetString(title.Bytes).Trim(), title, code, start));
        }

        if (reader.Position != data.Length)
        {
            throw new InvalidDataException("Trailing data after Scripts.rvdata2.");
        }
        return scripts;
    }

    public ScriptEntry? FindByExactTitle(string title)
    {
        int index = FindIndexByExactTitle(title);

        return index >= 0 ? entries[index] : null;
    }

    public int FindIndexByExactTitle(string title) =>
        entries.FindIndex(entry =>
            string.Equals(entry.Title, title, StringComparison.OrdinalIgnoreCase));

    private static ZLibStream OpenCode(ScriptEntry entry)
    {
        var bytes = entry.Code.Bytes;
        var input = new MemoryStream(bytes.Array!, bytes.Offset, bytes.Count, writable: false);

        return new ZLibStream(input, CompressionMode.Decompress);
    }

    public static string DecompressCode(ScriptEntry entry)
    {
        using var reader = new StreamReader(OpenCode(entry), Encoding.UTF8);

        return reader.ReadToEnd();
    }

    public void ValidateCode()
    {
        foreach (var entry in entries)
        {
            using var code = OpenCode(entry);

            code.CopyTo(Stream.Null);
        }
    }

    public byte[] Replace(int index, string title, byte[] code)
    {
        var entry = entries[index];
        using var output = new MemoryStream();

        // Keep all type tags, ivars and symbol declarations. Other scripts can refer back to them.
        output.Write(rawData.AsSpan(0, entry.Name.LengthOffset));
        MarshalWriter.WriteStringBody(output, Encoding.UTF8.GetBytes(title));
        output.Write(rawData.AsSpan(entry.Name.End, entry.Code.LengthOffset - entry.Name.End));
        MarshalWriter.WriteStringBody(output, CompressCode(code));
        output.Write(rawData.AsSpan(entry.Code.End));

        return output.ToArray();
    }

    public byte[] Insert(int index, string title, byte[] code)
    {
        int position = index == entries.Count ? rawData.Length : entries[index].Start;
        var ids = entries.Select(entry => entry.Id).ToHashSet();
        int newId = 1;

        while (ids.Contains(newId))
        {
            newId++;
        }
        using var output = new MemoryStream();

        output.Write(ArrayHeader);
        MarshalWriter.WriteFixnum(output, entries.Count + 1);
        output.Write(rawData.AsSpan(entriesStart, position - entriesStart));
        output.WriteByte((byte)'[');
        MarshalWriter.WriteFixnum(output, 3);
        output.WriteByte((byte)'i');
        MarshalWriter.WriteFixnum(output, newId);

        // Plain byte strings introduce no symbols that could shift subsequent Marshal symbol links.
        output.WriteByte((byte)'"');
        MarshalWriter.WriteStringBody(output, Encoding.UTF8.GetBytes(title));
        output.WriteByte((byte)'"');
        MarshalWriter.WriteStringBody(output, CompressCode(code));
        output.Write(rawData.AsSpan(position));

        return output.ToArray();
    }

    private static byte[] CompressCode(byte[] data)
    {
        using var output = new MemoryStream();

        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(data);
        }
        return output.ToArray();
    }
}
