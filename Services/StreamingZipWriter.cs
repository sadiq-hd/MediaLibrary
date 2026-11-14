using System.Buffers;
using System.Text;
using MediaLibrary.Models;

namespace MediaLibrary.Services;

/// <summary>
/// Writes a standard stored (no compression) ZIP/ZIP64 archive using only async I/O.
/// Unlike ZipArchive over an HTTP response, it never performs synchronous writes to
/// Kestrel's response stream, and every file read / response write is cancellable.
/// </summary>
public static class StreamingZipWriter
{
    private const ushort Utf8AndDataDescriptor = 0x0808;
    private const ushort DosDate = 0x0021; // 1980-01-01
    private const int BufferSize = 128 * 1024;
    private static readonly uint[] CrcTable = BuildCrcTable();

    private sealed record Entry(byte[] Name, ulong Length, ulong LocalOffset, uint Crc, bool LargeSize);

    public static async Task WriteAsync(
        Stream destination, IEnumerable<MediaTrack> tracks, CancellationToken cancellationToken)
    {
        var centralEntries = new List<Entry>();
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        ulong offset = 0;

        try
        {
            foreach (var item in tracks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Check the file before writing its ZIP header so disappeared files can be skipped.
                FileStream source;
                try
                {
                    source = new FileStream(item.FullPath, FileMode.Open, FileAccess.Read,
                        FileShare.Read, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
                }
                catch (FileNotFoundException) { continue; }
                catch (DirectoryNotFoundException) { continue; }

                await using (source)
                {
                    var name = Encoding.UTF8.GetBytes(item.RelativePath.Replace('\\', '/'));
                    if (name.Length == 0 || name.Length > ushort.MaxValue)
                        throw new InvalidDataException("ZIP entry name exceeds the format limit.");

                    var length = checked((ulong)source.Length);
                    var largeSize = length >= uint.MaxValue;
                    var localOffset = offset;
                    var localHeader = BuildLocalHeader(name, length, largeSize);
                    await destination.WriteAsync(localHeader, cancellationToken);
                    offset += (ulong)localHeader.Length;

                    var remaining = length;
                    uint crc = uint.MaxValue;
                    while (remaining > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var read = await source.ReadAsync(
                            buffer.AsMemory(0, (int)Math.Min((ulong)buffer.Length, remaining)), cancellationToken);
                        if (read == 0) throw new EndOfStreamException("Media file changed during ZIP download.");
                        crc = UpdateCrc(crc, buffer.AsSpan(0, read));
                        await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                        remaining -= (ulong)read;
                        offset += (ulong)read;
                    }

                    crc = ~crc;
                    var descriptor = BuildDescriptor(crc, length, largeSize);
                    await destination.WriteAsync(descriptor, cancellationToken);
                    offset += (ulong)descriptor.Length;
                    centralEntries.Add(new Entry(name, length, localOffset, crc, largeSize));
                }
            }

            var directoryOffset = offset;
            foreach (var entry in centralEntries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var header = BuildCentralHeader(entry);
                await destination.WriteAsync(header, cancellationToken);
                offset += (ulong)header.Length;
            }

            var directorySize = offset - directoryOffset;
            var needsZip64 = centralEntries.Count >= ushort.MaxValue
                || directoryOffset >= uint.MaxValue || directorySize >= uint.MaxValue
                || centralEntries.Any(e => e.LargeSize || e.LocalOffset >= uint.MaxValue);

            if (needsZip64)
            {
                var end64 = BuildZip64End((ulong)centralEntries.Count, directorySize, directoryOffset);
                await destination.WriteAsync(end64, cancellationToken);
                offset += (ulong)end64.Length;
                var locator = BuildZip64Locator(offset - (ulong)end64.Length);
                await destination.WriteAsync(locator, cancellationToken);
            }

            var end = BuildEnd(centralEntries.Count, directorySize, directoryOffset);
            await destination.WriteAsync(end, cancellationToken);
            await destination.FlushAsync(cancellationToken);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static byte[] BuildLocalHeader(byte[] name, ulong size, bool large)
    {
        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        writer.Write(0x04034b50u);
        writer.Write((ushort)(large ? 45 : 20));
        writer.Write(Utf8AndDataDescriptor);
        writer.Write((ushort)0); // stored: no compression, MP3/MP4 are already compressed
        writer.Write((ushort)0); // modification time
        writer.Write(DosDate);
        writer.Write(0u); // CRC supplied in data descriptor
        writer.Write(large ? uint.MaxValue : 0u);
        writer.Write(large ? uint.MaxValue : 0u);
        writer.Write(checked((ushort)name.Length));
        writer.Write((ushort)(large ? 20 : 0));
        writer.Write(name);
        if (large)
        {
            writer.Write((ushort)1);  // ZIP64 extended info
            writer.Write((ushort)16); // original and compressed sizes
            writer.Write(size);
            writer.Write(size);
        }
        return ms.ToArray();
    }

    private static byte[] BuildDescriptor(uint crc, ulong size, bool large)
    {
        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        writer.Write(0x08074b50u);
        writer.Write(crc);
        if (large)
        {
            writer.Write(size);
            writer.Write(size);
        }
        else
        {
            writer.Write(checked((uint)size));
            writer.Write(checked((uint)size));
        }
        return ms.ToArray();
    }

    private static byte[] BuildCentralHeader(Entry entry)
    {
        var largeOffset = entry.LocalOffset >= uint.MaxValue;
        var zip64Bytes = (entry.LargeSize ? 16 : 0) + (largeOffset ? 8 : 0);
        var useZip64 = entry.LargeSize || largeOffset;
        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        writer.Write(0x02014b50u);
        writer.Write((ushort)(useZip64 ? 45 : 20)); // version made by
        writer.Write((ushort)(useZip64 ? 45 : 20)); // version needed
        writer.Write(Utf8AndDataDescriptor);
        writer.Write((ushort)0); // stored
        writer.Write((ushort)0); // time
        writer.Write(DosDate);
        writer.Write(entry.Crc);
        writer.Write(entry.LargeSize ? uint.MaxValue : checked((uint)entry.Length));
        writer.Write(entry.LargeSize ? uint.MaxValue : checked((uint)entry.Length));
        writer.Write(checked((ushort)entry.Name.Length));
        writer.Write((ushort)(useZip64 ? 4 + zip64Bytes : 0));
        writer.Write((ushort)0); // comment length
        writer.Write((ushort)0); // disk number start
        writer.Write((ushort)0); // internal attributes
        writer.Write(0u); // external attributes
        writer.Write(largeOffset ? uint.MaxValue : checked((uint)entry.LocalOffset));
        writer.Write(entry.Name);
        if (useZip64)
        {
            writer.Write((ushort)1);
            writer.Write(checked((ushort)zip64Bytes));
            if (entry.LargeSize)
            {
                writer.Write(entry.Length);
                writer.Write(entry.Length);
            }
            if (largeOffset) writer.Write(entry.LocalOffset);
        }
        return ms.ToArray();
    }

    private static byte[] BuildZip64End(ulong count, ulong directorySize, ulong directoryOffset)
    {
        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        writer.Write(0x06064b50u);
        writer.Write(44ul); // size of remaining end record
        writer.Write((ushort)45); // version made by
        writer.Write((ushort)45); // version needed
        writer.Write(0u); // disk
        writer.Write(0u); // central directory disk
        writer.Write(count); // entries on disk
        writer.Write(count); // total entries
        writer.Write(directorySize);
        writer.Write(directoryOffset);
        return ms.ToArray();
    }

    private static byte[] BuildZip64Locator(ulong zip64EndOffset)
    {
        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        writer.Write(0x07064b50u);
        writer.Write(0u); // disk containing ZIP64 end
        writer.Write(zip64EndOffset);
        writer.Write(1u); // total disks
        return ms.ToArray();
    }

    private static byte[] BuildEnd(int count, ulong directorySize, ulong directoryOffset)
    {
        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        writer.Write(0x06054b50u);
        writer.Write((ushort)0); // disk
        writer.Write((ushort)0); // directory disk
        writer.Write((ushort)Math.Min(count, ushort.MaxValue));
        writer.Write((ushort)Math.Min(count, ushort.MaxValue));
        writer.Write((uint)Math.Min(directorySize, uint.MaxValue));
        writer.Write((uint)Math.Min(directoryOffset, uint.MaxValue));
        writer.Write((ushort)0); // comment
        return ms.ToArray();
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint value = i;
            for (var bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? 0xedb88320u ^ (value >> 1) : value >> 1;
            table[i] = value;
        }
        return table;
    }

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes)
            crc = CrcTable[(crc ^ value) & 0xff] ^ (crc >> 8);
        return crc;
    }
}
