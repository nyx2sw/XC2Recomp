using System.Buffers.Binary;
using System.Text;

namespace XC3.Core;

public sealed record RomfsEntryInfo(string Path, ulong DataOffset, ulong Size);

/// <summary>
/// Leitor leve e determinístico de imagens Nintendo Switch Horizon RomFS (.romfs),
/// usado para validar tabelas de hash e leitura de arquivos grandes (> 4 GiB) como bf3.arh/bf3.ard.
/// </summary>
public sealed class RomfsReader : IDisposable
{
    readonly FileStream stream;
    readonly ulong dirHashOff, dirHashSize;
    readonly ulong dirMetaOff, dirMetaSize;
    readonly ulong fileHashOff, fileHashSize;
    readonly ulong fileMetaOff, fileMetaSize;
    readonly ulong dataOff;
    readonly byte[] dirHashBytes, dirMetaBytes, fileHashBytes, fileMetaBytes;

    public long FileLength => stream.Length;
    public ulong DataOffset => dataOff;

    RomfsReader(FileStream fs)
    {
        stream = fs;
        if (fs.Length < 0x50)
            throw new InvalidDataException($"Imagem RomFS truncada ({fs.Length} B).");

        Span<byte> hdr = stackalloc byte[0x50];
        ReadExact(fs, hdr);
        ulong hdrSize = BinaryPrimitives.ReadUInt64LittleEndian(hdr.Slice(0, 8));
        if (hdrSize != 0x50UL)
            throw new InvalidDataException($"Tamanho de cabeçalho RomFS inválido: 0x{hdrSize:X}.");

        dirHashOff = BinaryPrimitives.ReadUInt64LittleEndian(hdr.Slice(8, 8));
        dirHashSize = BinaryPrimitives.ReadUInt64LittleEndian(hdr.Slice(16, 8));
        dirMetaOff = BinaryPrimitives.ReadUInt64LittleEndian(hdr.Slice(24, 8));
        dirMetaSize = BinaryPrimitives.ReadUInt64LittleEndian(hdr.Slice(32, 8));
        fileHashOff = BinaryPrimitives.ReadUInt64LittleEndian(hdr.Slice(40, 8));
        fileHashSize = BinaryPrimitives.ReadUInt64LittleEndian(hdr.Slice(48, 8));
        fileMetaOff = BinaryPrimitives.ReadUInt64LittleEndian(hdr.Slice(56, 8));
        fileMetaSize = BinaryPrimitives.ReadUInt64LittleEndian(hdr.Slice(64, 8));
        dataOff = BinaryPrimitives.ReadUInt64LittleEndian(hdr.Slice(72, 8));

        ulong totalLen = checked((ulong)fs.Length);
        ValidateRange(dirHashOff, dirHashSize, totalLen, "dirHash");
        ValidateRange(dirMetaOff, dirMetaSize, totalLen, "dirMeta");
        ValidateRange(fileHashOff, fileHashSize, totalLen, "fileHash");
        ValidateRange(fileMetaOff, fileMetaSize, totalLen, "fileMeta");
        if (dataOff < 0x50 || dataOff > totalLen)
            throw new InvalidDataException($"dataOff RomFS inválido: 0x{dataOff:X}.");

        dirHashBytes = ReadRegion(fs, dirHashOff, dirHashSize);
        dirMetaBytes = ReadRegion(fs, dirMetaOff, dirMetaSize);
        fileHashBytes = ReadRegion(fs, fileHashOff, fileHashSize);
        fileMetaBytes = ReadRegion(fs, fileMetaOff, fileMetaSize);
    }

    public static RomfsReader Open(string path)
    {
        var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024);
        try { return new RomfsReader(fs); }
        catch { fs.Dispose(); throw; }
    }

    public bool TryLookupFile(string path, out RomfsEntryInfo info)
    {
        string[] parts = path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            info = default!;
            return false;
        }

        uint curDirOff = 0;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (!TryLookupChildDir(curDirOff, parts[i], out curDirOff))
            {
                info = default!;
                return false;
            }
        }

        return TryLookupChildFile(curDirOff, parts[^1], "/" + string.Join('/', parts), out info);
    }

    public byte[] ReadFileSlice(RomfsEntryInfo entry, ulong offset, int length)
    {
        if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
        if (offset > entry.Size || (ulong)length > entry.Size - offset)
            throw new ArgumentOutOfRangeException(nameof(length), "Leitura excede o tamanho do arquivo no RomFS.");

        byte[] buf = new byte[length];
        if (length == 0) return buf;
        stream.Position = checked((long)(dataOff + entry.DataOffset + offset));
        ReadExact(stream, buf);
        return buf;
    }

    bool TryLookupChildDir(uint parentDirOff, string name, out uint dirOff)
    {
        byte[] nameBytes = Encoding.UTF8.GetBytes(name);
        uint bucketCount = checked((uint)(dirHashSize / 4));
        uint bucket = NupArchive.RomfsHash(parentDirOff, nameBytes) % bucketCount;
        uint cur = BinaryPrimitives.ReadUInt32LittleEndian(dirHashBytes.AsSpan((int)(bucket * 4), 4));

        while (cur != uint.MaxValue)
        {
            int o = checked((int)cur);
            uint pOff = BinaryPrimitives.ReadUInt32LittleEndian(dirMetaBytes.AsSpan(o, 4));
            uint hashNext = BinaryPrimitives.ReadUInt32LittleEndian(dirMetaBytes.AsSpan(o + 16, 4));
            uint nameLen = BinaryPrimitives.ReadUInt32LittleEndian(dirMetaBytes.AsSpan(o + 20, 4));
            if (pOff == parentDirOff && nameLen == (uint)nameBytes.Length &&
                dirMetaBytes.AsSpan(o + 24, (int)nameLen).SequenceEqual(nameBytes))
            {
                dirOff = cur;
                return true;
            }
            cur = hashNext;
        }

        dirOff = 0;
        return false;
    }

    bool TryLookupChildFile(uint parentDirOff, string name, string normalizedPath, out RomfsEntryInfo info)
    {
        byte[] nameBytes = Encoding.UTF8.GetBytes(name);
        uint bucketCount = checked((uint)(fileHashSize / 4));
        uint bucket = NupArchive.RomfsHash(parentDirOff, nameBytes) % bucketCount;
        uint cur = BinaryPrimitives.ReadUInt32LittleEndian(fileHashBytes.AsSpan((int)(bucket * 4), 4));

        while (cur != uint.MaxValue)
        {
            int o = checked((int)cur);
            uint pOff = BinaryPrimitives.ReadUInt32LittleEndian(fileMetaBytes.AsSpan(o, 4));
            ulong relOff = BinaryPrimitives.ReadUInt64LittleEndian(fileMetaBytes.AsSpan(o + 8, 8));
            ulong sz = BinaryPrimitives.ReadUInt64LittleEndian(fileMetaBytes.AsSpan(o + 16, 8));
            uint hashNext = BinaryPrimitives.ReadUInt32LittleEndian(fileMetaBytes.AsSpan(o + 24, 4));
            uint nameLen = BinaryPrimitives.ReadUInt32LittleEndian(fileMetaBytes.AsSpan(o + 28, 4));

            if (pOff == parentDirOff && nameLen == (uint)nameBytes.Length &&
                fileMetaBytes.AsSpan(o + 32, (int)nameLen).SequenceEqual(nameBytes))
            {
                if (dataOff + relOff + sz > (ulong)stream.Length)
                    throw new InvalidDataException($"Entrada RomFS '{normalizedPath}' aponta além do fim da imagem.");
                info = new RomfsEntryInfo(normalizedPath, relOff, sz);
                return true;
            }
            cur = hashNext;
        }

        info = default!;
        return false;
    }

    static void ValidateRange(ulong off, ulong sz, ulong total, string label)
    {
        if (off < 0x50 || off > total || sz > total - off || sz > 256UL * 1024UL * 1024UL)
            throw new InvalidDataException($"Tabela RomFS '{label}' fora dos limites (off=0x{off:X}, size={sz}).");
    }

    static byte[] ReadRegion(FileStream fs, ulong off, ulong sz)
    {
        byte[] buf = new byte[checked((int)sz)];
        fs.Position = checked((long)off);
        ReadExact(fs, buf);
        return buf;
    }

    static void ReadExact(Stream s, Span<byte> buf)
    {
        int read = 0;
        while (read < buf.Length)
        {
            int n = s.Read(buf.Slice(read));
            if (n <= 0) throw new EndOfStreamException("EOF inesperado ao ler imagem RomFS.");
            read += n;
        }
    }

    public void Dispose() => stream.Dispose();
}
