using System.IO.Compression;
using System.Text;

namespace OptionsPatch;

internal sealed record ScriptEntry(
    int Id,
    string Title,
    byte[] Compressed,
    int RawStart,
    int RawEnd);

internal sealed class ScriptsFile
{
    private static ReadOnlySpan<byte> ArrayHeader => "\x04\x08["u8;

    private readonly byte[] rawData;
    private readonly List<ScriptEntry> entries = new();

    public IReadOnlyList<ScriptEntry> Entries => entries;

    private ScriptsFile(byte[] rawData)
    {
        this.rawData = rawData;
    }

    public static ScriptsFile Read(byte[] data)
    {
        var reader = new MarshalReader(data);

        if (!reader.ReadBytes(ArrayHeader.Length).AsSpan().SequenceEqual(ArrayHeader))
        {
            throw new InvalidDataException("Not a Ruby Marshal array (Scripts.rvdata2).");
        }

        int count = reader.ReadFixnum();
        if (count < 0)
        {
            throw new InvalidDataException($"Invalid script entry count: {count}");
        }

        var scripts = new ScriptsFile(data);

        for (int i = 0; i < count; i++)
        {
            int start = reader.Position;
            object? value = reader.ReadValue();
            int end = reader.Position;

            if (value is not List<object?> item ||
                item is not [int id, byte[] titleBytes, byte[] compressed])
            {
                throw new InvalidDataException($"Invalid script entry at index {i}.");
            }

            scripts.entries.Add(new ScriptEntry(
                id,
                Encoding.UTF8.GetString(titleBytes),
                compressed,
                start,
                end));
        }

        if (reader.Position != data.Length)
        {
            throw new InvalidDataException("Trailing data after Scripts.rvdata2.");
        }

        return scripts;
    }

    public ScriptEntry? FindByExactTitle(string title)
    {
        return entries.FirstOrDefault(entry =>
            string.Equals(entry.Title.Trim(), title, StringComparison.OrdinalIgnoreCase));
    }

    public int FindIndexByExactTitle(string title)
    {
        return entries.FindIndex(entry =>
            string.Equals(entry.Title.Trim(), title, StringComparison.OrdinalIgnoreCase));
    }

    public int FindIndexContainingTitle(params string[] titles)
    {
        return entries.FindIndex(entry =>
            titles.Any(title => entry.Title.Contains(title, StringComparison.OrdinalIgnoreCase)));
    }

    public bool ContainsTitle(string title)
    {
        return entries.Any(entry => entry.Title.Contains(title, StringComparison.OrdinalIgnoreCase));
    }

    public int CreateNewId()
    {
        return entries.Max(entry => entry.Id) + 1;
    }

    public static string DecompressCode(ScriptEntry entry)
    {
        using var input = new MemoryStream(entry.Compressed);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(zlib, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public byte[] Replace(int index, int id, string title, byte[] code)
    {
        return Build(index, replace: true, id, title, code);
    }

    public byte[] Insert(int index, int id, string title, byte[] code)
    {
        return Build(index, replace: false, id, title, code);
    }

    private byte[] Build(int index, bool replace, int id, string title, byte[] code)
    {
        byte[] compressed = CompressCode(code);
        byte[] newEntryBytes = MarshalWriter.EncodeEntry(id, title, compressed);

        int count = entries.Count + (replace ? 0 : 1);
        using var output = new MemoryStream();

        output.Write(ArrayHeader);
        output.Write(MarshalWriter.EncodeFixnum(count));

        for (int i = 0; i < entries.Count; i++)
        {
            if (i == index)
            {
                output.Write(newEntryBytes);
                if (replace)
                {
                    continue;
                }
            }

            var entry = entries[i];
            output.Write(rawData, entry.RawStart, entry.RawEnd - entry.RawStart);
        }

        return output.ToArray();
    }

    private static byte[] CompressCode(byte[] data)
    {
        using var output = new MemoryStream();

        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(data, 0, data.Length);
        }

        return output.ToArray();
    }
}
