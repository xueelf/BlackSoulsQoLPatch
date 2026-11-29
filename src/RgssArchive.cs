using System.Text;

namespace OptionsPatch;

internal sealed record ArchiveEntry(
    string Name,
    uint Offset,
    uint Size,
    uint Key,
    byte[] EncryptedName);

internal sealed class RgssArchive
{
    private const int EntryHeaderSize = 16;
    private static ReadOnlySpan<byte> Header => "RGSSAD\0\x03"u8;

    public uint Seed { get; }
    public uint MasterKey { get; }
    public IReadOnlyList<ArchiveEntry> Entries => entries;

    private readonly List<ArchiveEntry> entries = new();

    private RgssArchive(uint seed, uint masterKey)
    {
        Seed = seed;
        MasterKey = masterKey;
    }

    public static RgssArchive Read(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        if (!reader.ReadBytes(Header.Length).AsSpan().SequenceEqual(Header))
        {
            throw new InvalidDataException("Not an RGSS3A (version 3) archive.");
        }

        uint seed = reader.ReadUInt32();
        uint masterKey = unchecked(seed * 9 + 3);
        var archive = new RgssArchive(seed, masterKey);

        while (true)
        {
            if (stream.Position + EntryHeaderSize > stream.Length)
            {
                throw new InvalidDataException("Unexpected end of archive table of contents.");
            }

            uint offset = reader.ReadUInt32() ^ masterKey;
            uint size = reader.ReadUInt32() ^ masterKey;
            uint key = reader.ReadUInt32() ^ masterKey;
            uint nameLength = reader.ReadUInt32() ^ masterKey;

            if (offset == 0)
            {
                break;
            }

            if (nameLength > 1_000_000)
            {
                throw new InvalidDataException($"Invalid filename length: {nameLength}");
            }

            byte[] encryptedName = reader.ReadBytes((int)nameLength);
            if (encryptedName.Length != nameLength)
            {
                throw new InvalidDataException("Unexpected end of archive filename.");
            }

            byte[] nameBytes = new byte[encryptedName.Length];
            for (int i = 0; i < nameBytes.Length; i++)
            {
                nameBytes[i] = (byte)(encryptedName[i] ^ (byte)(masterKey >> (8 * (i % 4))));
            }

            archive.entries.Add(new ArchiveEntry(
                Encoding.UTF8.GetString(nameBytes),
                offset,
                size,
                key,
                encryptedName));
        }

        return archive;
    }

    public ArchiveEntry? FindEntry(string path)
    {
        return entries.FirstOrDefault(entry =>
            string.Equals(entry.Name.Replace('\\', '/'), path, StringComparison.OrdinalIgnoreCase));
    }

    public byte[] Extract(string archivePath, ArchiveEntry entry)
    {
        using var stream = File.OpenRead(archivePath);
        stream.Position = entry.Offset;

        byte[] encrypted = new byte[entry.Size];
        stream.ReadExactly(encrypted);

        return XorPayload(encrypted, entry.Key);
    }

    public static void Replace(
        string sourcePath,
        string destinationPath,
        RgssArchive archive,
        ArchiveEntry target,
        byte[] newData)
    {
        uint newKey = RandomKey();
        uint newSize = (uint)newData.Length;
        byte[] encryptedData = XorPayload(newData, newKey);

        long tocSize = Header.Length + sizeof(uint) + EntryHeaderSize;
        foreach (var entry in archive.Entries)
        {
            tocSize += EntryHeaderSize + entry.EncryptedName.Length;
        }

        var offsets = new List<uint>(archive.Entries.Count);
        long offset = tocSize;
        foreach (var entry in archive.Entries)
        {
            if (offset > uint.MaxValue)
            {
                throw new InvalidOperationException("Archive exceeds 4 GiB; RGSS3A cannot address it.");
            }

            offsets.Add((uint)offset);
            offset += ReferenceEquals(entry, target) ? newSize : entry.Size;
        }

        if (offset > uint.MaxValue)
        {
            throw new InvalidOperationException("Archive exceeds 4 GiB; RGSS3A cannot address it.");
        }

        using var source = File.OpenRead(sourcePath);
        using var destination = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var writer = new BinaryWriter(destination, Encoding.UTF8, leaveOpen: true);

        writer.Write(Header);
        writer.Write(archive.Seed);

        for (int i = 0; i < archive.Entries.Count; i++)
        {
            ArchiveEntry entry = archive.Entries[i];
            uint size = ReferenceEquals(entry, target) ? newSize : entry.Size;
            uint key = ReferenceEquals(entry, target) ? newKey : entry.Key;

            writer.Write(offsets[i] ^ archive.MasterKey);
            writer.Write(size ^ archive.MasterKey);
            writer.Write(key ^ archive.MasterKey);
            writer.Write((uint)entry.EncryptedName.Length ^ archive.MasterKey);
            writer.Write(entry.EncryptedName);
        }

        for (int i = 0; i < 4; i++)
        {
            writer.Write(0u ^ archive.MasterKey);
        }

        byte[] buffer = new byte[1024 * 1024];
        for (int i = 0; i < archive.Entries.Count; i++)
        {
            ArchiveEntry entry = archive.Entries[i];
            if (destination.Position != offsets[i])
            {
                throw new InvalidOperationException($"Offset mismatch while writing {entry.Name}.");
            }

            if (ReferenceEquals(entry, target))
            {
                destination.Write(encryptedData);
                continue;
            }

            source.Position = entry.Offset;
            long remaining = entry.Size;
            while (remaining > 0)
            {
                int bytesRead = source.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                if (bytesRead == 0)
                {
                    throw new InvalidDataException($"Unexpected end of source archive while copying {entry.Name}.");
                }

                destination.Write(buffer, 0, bytesRead);
                remaining -= bytesRead;
            }
        }
    }

    private static uint RandomKey()
    {
        Span<byte> bytes = stackalloc byte[4];
        Random.Shared.NextBytes(bytes);
        return BitConverter.ToUInt32(bytes);
    }

    private static byte[] XorPayload(byte[] data, uint key)
    {
        var output = new byte[data.Length];
        int offset = 0;

        while (offset < data.Length)
        {
            int blockSize = Math.Min(4, data.Length - offset);
            for (int i = 0; i < blockSize; i++)
            {
                output[offset + i] = (byte)(data[offset + i] ^ (byte)(key >> (8 * i)));
            }
            offset += blockSize;
            if (offset < data.Length)
            {
                key = unchecked(key * 7 + 3);
            }
        }

        return output;
    }
}
