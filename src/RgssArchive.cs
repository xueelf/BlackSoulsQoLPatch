using System.Text;

namespace OptionsPatch;

internal sealed record ArchiveEntry(
    string Name,
    uint Offset,
    uint Size,
    uint Key,
    byte[] EncryptedName);

internal sealed class RgssArchive : IDisposable
{
    private const int EntryHeaderSize = 4 * sizeof(uint);
    private static ReadOnlySpan<byte> Header => "RGSSAD\0\x03"u8;

    private readonly FileStream source;
    private readonly uint seed;
    private readonly uint masterKey;
    private readonly List<ArchiveEntry> entries = new();

    public IReadOnlyList<ArchiveEntry> Entries => entries;

    public static RgssArchive Read(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

        try
        {
            return new RgssArchive(stream);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private RgssArchive(FileStream source)
    {
        this.source = source;
        using var reader = new BinaryReader(source, Encoding.UTF8, leaveOpen: true);

        if (!reader.ReadBytes(Header.Length).AsSpan().SequenceEqual(Header))
        {
            throw new InvalidDataException("Not an RGSS3A (version 3) archive.");
        }
        seed = reader.ReadUInt32();
        masterKey = unchecked(seed * 9 + 3);

        uint offset;

        while ((offset = reader.ReadUInt32() ^ masterKey) != 0)
        {
            uint size = reader.ReadUInt32() ^ masterKey;
            uint key = reader.ReadUInt32() ^ masterKey;
            uint nameLength = reader.ReadUInt32() ^ masterKey;

            if ((long)offset + size > source.Length)
            {
                throw new InvalidDataException("Archive entry extends beyond the end of the file.");
            }

            if (nameLength > 1_000_000 || nameLength > source.Length - source.Position)
            {
                throw new InvalidDataException($"Invalid archive filename length: {nameLength}");
            }
            byte[] encryptedName = reader.ReadBytes((int)nameLength);
            byte[] nameBytes = new byte[encryptedName.Length];

            for (int i = 0; i < nameBytes.Length; i++)
            {
                nameBytes[i] = (byte)(encryptedName[i] ^ (masterKey >> (8 * (i % 4))));
            }
            string name = Encoding.UTF8.GetString(nameBytes).Replace('\\', '/');

            entries.Add(new ArchiveEntry(name, offset, size, key, encryptedName));
        }

        if (entries.Any(entry => entry.Offset < source.Position))
        {
            throw new InvalidDataException("Archive entry overlaps the table of contents.");
        }
    }

    public void Dispose() => source.Dispose();

    public ArchiveEntry? FindEntry(string path)
    {
        string name = path.Replace('\\', '/');

        return entries.FirstOrDefault(entry =>
            string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    public byte[] Extract(ArchiveEntry entry)
    {
        source.Position = entry.Offset;
        var data = new byte[checked((int)entry.Size)];

        source.ReadExactly(data);
        XorPayload(data, entry.Key);

        return data;
    }

    public void Replace(string destinationPath, ArchiveEntry target, byte[] newData)
    {
        using var destination = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new BinaryWriter(destination, Encoding.UTF8, leaveOpen: true);

        writer.Write(Header);
        writer.Write(seed);

        long offset = Header.Length + sizeof(uint) + EntryHeaderSize
            + entries.Sum(entry => (long)EntryHeaderSize + entry.EncryptedName.Length);

        foreach (var entry in entries)
        {
            uint size = ReferenceEquals(entry, target) ? (uint)newData.Length : entry.Size;

            writer.Write(checked((uint)offset) ^ masterKey);
            writer.Write(size ^ masterKey);
            writer.Write(entry.Key ^ masterKey);
            writer.Write((uint)entry.EncryptedName.Length ^ masterKey);
            writer.Write(entry.EncryptedName);
            offset += size;
        }

        if (offset > uint.MaxValue)
        {
            throw new InvalidDataException("Archive exceeds the RGSS3A size limit of 4 GiB.");
        }

        for (int i = 0; i < 4; i++)
        {
            writer.Write(masterKey);
        }
        byte[] buffer = new byte[1024 * 1024];

        foreach (var entry in entries)
        {
            if (ReferenceEquals(entry, target))
            {
                byte[] payload = (byte[])newData.Clone();

                XorPayload(payload, target.Key);
                destination.Write(payload);
                continue;
            }
            source.Position = entry.Offset;
            long remaining = entry.Size;

            while (remaining > 0)
            {
                int count = (int)Math.Min(buffer.Length, remaining);

                source.ReadExactly(buffer.AsSpan(0, count));
                destination.Write(buffer, 0, count);
                remaining -= count;
            }
        }
    }

    private static void XorPayload(Span<byte> data, uint key)
    {
        for (int i = 0; i < data.Length; i++)
        {
            int index = i % 4;

            data[i] ^= (byte)(key >> (8 * index));

            if (index == 3)
            {
                key = unchecked(key * 7 + 3);
            }
        }
    }
}
