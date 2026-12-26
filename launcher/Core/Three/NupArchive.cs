using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace XC3.Core;

/// <summary>
/// Leitor rigoroso de contêineres NUP v1, validador estrutural/segurança, inspecionador sem escrita
/// e construtor determinístico em fluxo de imagens Horizon RomFS (.romfs) com suporte > 4 GiB.
/// </summary>
public sealed class NupArchive : IDisposable
{
    public const int HeaderSize = 0x80;
    public const int NacpSize = 0x4000;
    const int StreamChunkBytes = 4 * 1024 * 1024;
    const ulong MaxInMemoryVerifyBytes = 64UL * 1024 * 1024;

    static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    readonly FileStream stream;
    readonly long fileLength;
    readonly byte[] strtab;
    readonly PackageRec[] packages;
    readonly DirRec[] dirs;
    readonly FileRec[] files;
    readonly uint[] children;
    readonly ZstdNative? zstd;
    IntPtr dstream;
    bool disposed;

    public string FilePath { get; }
    public long FileLength => fileLength;
    public string TocSha256Hex { get; }
    public int PackageCount => packages.Length;
    public int DirCount => dirs.Length;
    public int FileCount => files.Length;
    public int DistinctExtentCount { get; }
    public bool ZstdAvailable => zstd != null;
    public string? ZstdPath => zstd?.LibraryPath;

    public readonly record struct PackageRec(
        int Slot,
        ulong TitleId,
        uint RootDirIndex,
        uint RawVersion,
        byte Kind,
        ulong MetaOffset,
        uint MetaBytes
    );

    public readonly record struct DirRec(uint NameOff, uint NameLen, uint FirstChild, uint ChildCount);

    public readonly record struct FileRec(
        int Index,
        string Name,
        ulong RawSize,
        ulong BlobOffset,
        ulong StoredSize,
        uint Compression,
        byte[] Sha256
    )
    {
        public string Sha256Hex => Convert.ToHexString(Sha256).ToLowerInvariant();
    }

    public readonly record struct TreeFileEntry(string RelativePath, FileRec File);

    NupArchive(
        string path,
        FileStream fs,
        string tocShaHex,
        byte[] strBytes,
        PackageRec[] pkgArr,
        DirRec[] dirArr,
        FileRec[] fileArr,
        uint[] childArr,
        int distinctExtents,
        ZstdNative? zstdLib)
    {
        FilePath = path;
        stream = fs;
        fileLength = fs.Length;
        TocSha256Hex = tocShaHex;
        strtab = strBytes;
        packages = pkgArr;
        dirs = dirArr;
        files = fileArr;
        children = childArr;
        DistinctExtentCount = distinctExtents;
        zstd = zstdLib;
    }

    public static NupArchive Open(string nupPath, IEnumerable<string>? extraZstdSearchDirs = null)
    {
        if (!File.Exists(nupPath))
            throw new FileNotFoundException("Arquivo .nup não encontrado.", nupPath);

        var fs = new FileStream(nupPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024);
        try
        {
            if (fs.Length < HeaderSize)
                throw new InvalidDataException($"Arquivo .nup truncado ({fs.Length} bytes < {HeaderSize}).");

            Span<byte> hdr = stackalloc byte[HeaderSize];
            ReadExact(fs, hdr);
            if (hdr[0] != (byte)'N' || hdr[1] != (byte)'U' || hdr[2] != (byte)'P' || hdr[3] != 1)
                throw new InvalidDataException("Assinatura NUP v1 inválida (esperado 'NUP\\x01').");

            ulong tocOff = BinaryPrimitives.ReadUInt64LittleEndian(hdr.Slice(0x08, 8));
            ulong tocSz = BinaryPrimitives.ReadUInt64LittleEndian(hdr.Slice(0x10, 8));
            ReadOnlySpan<byte> expectedTocSha = hdr.Slice(0x18, 32);

            ulong fileLenU = checked((ulong)fs.Length);
            if (tocOff < HeaderSize || tocSz < 0x30 || tocSz > 256UL * 1024 * 1024 ||
                tocOff > fileLenU || tocSz > fileLenU - tocOff)
            {
                throw new InvalidDataException($"Extensão do TOC inválida (offset=0x{tocOff:X}, size={tocSz}, arquivo={fileLenU}).");
            }

            fs.Position = checked((long)tocOff);
            byte[] tocBytes = new byte[checked((int)tocSz)];
            ReadExact(fs, tocBytes);

            byte[] actualTocSha = SHA256.HashData(tocBytes);
            if (!actualTocSha.AsSpan().SequenceEqual(expectedTocSha))
                throw new InvalidDataException("Falha na verificação SHA-256 do índice TOC do arquivo .nup (índice corrompido).");

            if (tocBytes[0] != (byte)'T' || tocBytes[1] != (byte)'O' || tocBytes[2] != (byte)'C' || tocBytes[3] != 1)
                throw new InvalidDataException("Assinatura TOC v1 inválida (esperado 'TOC\\x01').");

            uint nPkg = BinaryPrimitives.ReadUInt32LittleEndian(tocBytes.AsSpan(4, 4));
            ulong nDirU = BinaryPrimitives.ReadUInt64LittleEndian(tocBytes.AsSpan(8, 8));
            ulong nFileU = BinaryPrimitives.ReadUInt64LittleEndian(tocBytes.AsSpan(16, 8));
            ulong strOffU = BinaryPrimitives.ReadUInt64LittleEndian(tocBytes.AsSpan(24, 8));
            ulong strLenU = BinaryPrimitives.ReadUInt64LittleEndian(tocBytes.AsSpan(32, 8));

            if (nPkg == 0 || nPkg > 1024)
                throw new InvalidDataException($"Número de pacotes inválido no TOC: {nPkg}.");
            if (nDirU > 1_000_000 || nFileU > 5_000_000)
                throw new InvalidDataException($"Contagens do TOC fora do limite suportado (dirs={nDirU}, files={nFileU}).");
            if (strOffU > tocSz || strLenU > tocSz - strOffU)
                throw new InvalidDataException("Tabela de strings do TOC fora dos limites.");

            ulong pkgBytesU = (ulong)nPkg * 0x40UL;
            ulong dirBytesU = nDirU * 24UL;
            ulong fileBytesU = nFileU * 80UL;
            ulong dirSecOffU = 0x30UL + pkgBytesU;
            ulong fileSecOffU = dirSecOffU + dirBytesU;
            ulong childSecOffU = fileSecOffU + fileBytesU;

            if (childSecOffU > strOffU || ((strOffU - childSecOffU) % 4UL) != 0)
                throw new InvalidDataException("Layout das seções internas do TOC é inválido ou inconsistente.");

            int nDir = checked((int)nDirU);
            int nFile = checked((int)nFileU);
            int strOff = checked((int)strOffU);
            int strLen = checked((int)strLenU);
            int dirSecOff = checked((int)dirSecOffU);
            int fileSecOff = checked((int)fileSecOffU);
            int childSecOff = checked((int)childSecOffU);

            byte[] strBytes = new byte[strLen];
            Buffer.BlockCopy(tocBytes, strOff, strBytes, 0, strLen);

            string ReadStrChecked(uint off, uint len)
            {
                if ((ulong)off + len > (ulong)strLen)
                    throw new InvalidDataException($"Referência de string fora da tabela do TOC (off={off}, len={len}, strtab={strLen}).");
                try
                {
                    return StrictUtf8.GetString(strBytes, checked((int)off), checked((int)len));
                }
                catch (DecoderFallbackException ex)
                {
                    throw new InvalidDataException("Nome de entrada UTF-8 inválido no TOC.", ex);
                }
            }

            var pkgArr = new PackageRec[nPkg];
            var seenTids = new HashSet<ulong>();
            for (int i = 0; i < nPkg; i++)
            {
                int o = 0x30 + i * 0x40;
                ulong tid = BinaryPrimitives.ReadUInt64LittleEndian(tocBytes.AsSpan(o, 8));
                uint root = BinaryPrimitives.ReadUInt32LittleEndian(tocBytes.AsSpan(o + 8, 4));
                uint rawVer = BinaryPrimitives.ReadUInt32LittleEndian(tocBytes.AsSpan(o + 0x14, 4));
                byte kind = tocBytes[o + 0x18];
                ulong metaOff = BinaryPrimitives.ReadUInt64LittleEndian(tocBytes.AsSpan(o + 0x20, 8));
                uint metaBytes = BinaryPrimitives.ReadUInt32LittleEndian(tocBytes.AsSpan(o + 0x28, 4));

                if (tid == 0)
                    throw new InvalidDataException($"Pacote no slot {i} possui Title ID nulo.");
                if (!seenTids.Add(tid))
                    throw new InvalidDataException($"Title ID duplicado no índice TOC: {tid:X16} (slot {i}).");
                if (root >= nDirU)
                    throw new InvalidDataException($"Diretório raiz inválido ({root}) no pacote {tid:X16} (slot {i}).");
                if (metaBytes > 0)
                {
                    if (metaBytes > 16U * 1024U * 1024U || metaOff < HeaderSize ||
                        metaOff > fileLenU || metaBytes > fileLenU - metaOff)
                    {
                        throw new InvalidDataException($"Extensão de metadados TLV inválida no pacote {tid:X16} (off=0x{metaOff:X}, size={metaBytes}).");
                    }
                    if (RangesOverlap(metaOff, metaBytes, tocOff, tocSz))
                        throw new InvalidDataException($"Metadados TLV do pacote {tid:X16} sobrepõem o índice TOC.");
                }

                pkgArr[i] = new PackageRec(i, tid, root, rawVer, kind, metaOff, metaBytes);
            }

            var dirArr = new DirRec[nDir];
            int childCount = checked((int)((strOffU - childSecOffU) / 4UL));
            for (int i = 0; i < nDir; i++)
            {
                int o = dirSecOff + i * 24;
                uint nOff = BinaryPrimitives.ReadUInt32LittleEndian(tocBytes.AsSpan(o, 4));
                uint nLen = BinaryPrimitives.ReadUInt32LittleEndian(tocBytes.AsSpan(o + 4, 4));
                uint firstChild = BinaryPrimitives.ReadUInt32LittleEndian(tocBytes.AsSpan(o + 8, 4));
                uint cCount = BinaryPrimitives.ReadUInt32LittleEndian(tocBytes.AsSpan(o + 12, 4));

                if ((ulong)nOff + nLen > (ulong)strLen)
                    throw new InvalidDataException($"Nome do diretório {i} fora da tabela de strings.");
                if ((ulong)firstChild + cCount > (ulong)childCount)
                    throw new InvalidDataException($"Lista de filhos fora dos limites no diretório {i}.");

                dirArr[i] = new DirRec(nOff, nLen, firstChild, cCount);
            }

            var fileArr = new FileRec[nFile];
            for (int i = 0; i < nFile; i++)
            {
                int o = fileSecOff + i * 80;
                uint nOff = BinaryPrimitives.ReadUInt32LittleEndian(tocBytes.AsSpan(o, 4));
                uint nLen = BinaryPrimitives.ReadUInt32LittleEndian(tocBytes.AsSpan(o + 4, 4));
                ulong rawSz = BinaryPrimitives.ReadUInt64LittleEndian(tocBytes.AsSpan(o + 8, 8));
                ulong blobOff = BinaryPrimitives.ReadUInt64LittleEndian(tocBytes.AsSpan(o + 16, 8));
                ulong storedSz = BinaryPrimitives.ReadUInt64LittleEndian(tocBytes.AsSpan(o + 24, 8));
                byte[] sha = new byte[32];
                Buffer.BlockCopy(tocBytes, o + 32, sha, 0, 32);
                uint comp = BinaryPrimitives.ReadUInt32LittleEndian(tocBytes.AsSpan(o + 64, 4));

                string name = ReadStrChecked(nOff, nLen);
                ValidateSegmentName(name, isRoot: false);

                if (comp != 0 && comp != 1)
                    throw new InvalidDataException($"Codec de compressão não suportado ({comp}) no arquivo '{name}'.");
                if (comp == 0 && storedSz != rawSz)
                    throw new InvalidDataException($"Arquivo sem compressão '{name}' tem storedSize ({storedSz}) != rawSize ({rawSz}).");
                if (storedSz > 0)
                {
                    if (blobOff < HeaderSize || blobOff > fileLenU || storedSz > fileLenU - blobOff)
                        throw new InvalidDataException($"Extensão do arquivo '{name}' está fora dos limites do .nup (off=0x{blobOff:X}, stored={storedSz}).");
                    if (RangesOverlap(blobOff, storedSz, tocOff, tocSz))
                        throw new InvalidDataException($"Extensão do arquivo '{name}' sobrepõe o índice TOC.");
                }

                fileArr[i] = new FileRec(i, name, rawSz, blobOff, storedSz, comp, sha);
            }

            var childArr = new uint[childCount];
            for (int i = 0; i < childCount; i++)
                childArr[i] = BinaryPrimitives.ReadUInt32LittleEndian(tocBytes.AsSpan(childSecOff + i * 4, 4));

            // Validação completa do grafo (sem ciclos, sem caminhos inseguros, sem colisões de nome, cobertura 100%)
            var seenDirs = new bool[nDir];
            var seenFiles = new bool[nFile];
            int seenDirCount = 0;
            int seenFileCount = 0;

            void ValidateSubtree(uint di, bool isRoot)
            {
                if (di >= (uint)nDir)
                    throw new InvalidDataException($"Referência de diretório fora dos limites: {di}.");
                if (seenDirs[di])
                    throw new InvalidDataException($"Diretório {di} referenciado mais de uma vez (ciclo ou árvore inválida).");
                seenDirs[di] = true;
                seenDirCount++;

                var d = dirArr[di];
                string dirName = ReadStrChecked(d.NameOff, d.NameLen);
                ValidateSegmentName(dirName, isRoot);

                var siblingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (uint ci = d.FirstChild; ci < d.FirstChild + d.ChildCount; ci++)
                {
                    uint entry = childArr[ci];
                    if (entry < (uint)nDir)
                    {
                        var sub = dirArr[entry];
                        string subName = ReadStrChecked(sub.NameOff, sub.NameLen);
                        ValidateSegmentName(subName, isRoot: false);
                        if (!siblingNames.Add(subName))
                            throw new InvalidDataException($"Nome de entrada duplicado no diretório {di}: '{subName}'.");
                        ValidateSubtree(entry, isRoot: false);
                    }
                    else
                    {
                        uint fi = entry - (uint)nDir;
                        if (fi >= (uint)nFile)
                            throw new InvalidDataException($"Referência de arquivo fora dos limites: {fi}.");
                        if (seenFiles[fi])
                            throw new InvalidDataException($"Arquivo {fi} ('{fileArr[fi].Name}') referenciado mais de uma vez no TOC.");
                        seenFiles[fi] = true;
                        seenFileCount++;
                        if (!siblingNames.Add(fileArr[fi].Name))
                            throw new InvalidDataException($"Nome de entrada duplicado no diretório {di}: '{fileArr[fi].Name}'.");
                    }
                }
            }

            foreach (var pkg in pkgArr)
                ValidateSubtree(pkg.RootDirIndex, isRoot: true);

            if (seenDirCount != nDir || seenFileCount != nFile)
            {
                throw new InvalidDataException(
                    $"Índice TOC inconsistente: {seenDirCount}/{nDir} diretórios e {seenFileCount}/{nFile} arquivos alcançáveis.");
            }

            // Validação de extents físicos: deduplicação exata permitida, sobreposição parcial proibida
            var extentKeyMap = new Dictionary<(ulong Pos, ulong Stored), (ulong Raw, uint Comp, string Sha)>();
            foreach (var f in fileArr)
            {
                if (f.StoredSize == 0) continue;
                var key = (f.BlobOffset, f.StoredSize);
                var val = (f.RawSize, f.Compression, f.Sha256Hex);
                if (extentKeyMap.TryGetValue(key, out var existing))
                {
                    if (existing != val)
                        throw new InvalidDataException($"Extensão física duplicada com metadados divergentes em '{f.Name}' (off=0x{f.BlobOffset:X}).");
                }
                else
                {
                    extentKeyMap[key] = val;
                }
            }

            var sortedExtents = extentKeyMap.Keys.OrderBy(k => k.Pos).ThenBy(k => k.Stored).ToArray();
            ulong prevEnd = HeaderSize;
            foreach (var (pos, stored) in sortedExtents)
            {
                if (pos < prevEnd)
                    throw new InvalidDataException($"Sobreposição parcial de extents físicos detectada no TOC em offset 0x{pos:X} (< 0x{prevEnd:X}).");
                prevEnd = pos + stored;
            }

            // Inclui extents de tamanho 0 distintos se existirem
            var allDistinct = new HashSet<(ulong Pos, ulong Stored, ulong Raw, uint Comp, string Sha)>();
            foreach (var f in fileArr)
                allDistinct.Add((f.BlobOffset, f.StoredSize, f.RawSize, f.Compression, f.Sha256Hex));

            string tocShaHex = Convert.ToHexString(actualTocSha).ToLowerInvariant();
            var zstdLib = ZstdNative.TryLoad(extraZstdSearchDirs);

            return new NupArchive(
                nupPath, fs, tocShaHex, strBytes,
                pkgArr, dirArr, fileArr, childArr, allDistinct.Count, zstdLib);
        }
        catch
        {
            fs.Dispose();
            throw;
        }
    }

    public PackageRec GetPackage(int slot) => packages[slot];
    public IReadOnlyList<PackageRec> GetPackages() => packages;
    public FileRec GetFileRecord(int fileIndex) => files[fileIndex];

    public string ReadString(uint off, uint len) =>
        StrictUtf8.GetString(strtab, checked((int)off), checked((int)len));

    public IEnumerable<(string Name, int Index, bool IsDir)> EnumerateChildren(uint dirIndex)
    {
        var d = dirs[dirIndex];
        for (uint ci = d.FirstChild; ci < d.FirstChild + d.ChildCount; ci++)
        {
            uint entry = children[ci];
            if (entry < (uint)dirs.Length)
            {
                var sub = dirs[entry];
                yield return (ReadString(sub.NameOff, sub.NameLen), checked((int)entry), true);
            }
            else
            {
                int fi = checked((int)(entry - (uint)dirs.Length));
                yield return (files[fi].Name, fi, false);
            }
        }
    }

    public IEnumerable<TreeFileEntry> EnumerateFilesRecursive(uint dirIndex, string prefix = "")
    {
        foreach (var (name, idx, isDir) in EnumerateChildren(dirIndex))
        {
            string rel = string.IsNullOrEmpty(prefix) ? name : $"{prefix}/{name}";
            if (isDir)
            {
                foreach (var child in EnumerateFilesRecursive((uint)idx, rel))
                    yield return child;
            }
            else
            {
                yield return new TreeFileEntry(rel, files[idx]);
            }
        }
    }

    public bool TryFindChildDir(uint parentDirIndex, string childName, out uint childDirIndex)
    {
        foreach (var (name, idx, isDir) in EnumerateChildren(parentDirIndex))
        {
            if (isDir && name.Equals(childName, StringComparison.OrdinalIgnoreCase))
            {
                childDirIndex = (uint)idx;
                return true;
            }
        }
        childDirIndex = 0;
        return false;
    }

    public bool TryFindChildFile(uint parentDirIndex, string fileName, out FileRec file)
    {
        foreach (var (name, idx, isDir) in EnumerateChildren(parentDirIndex))
        {
            if (!isDir && name.Equals(fileName, StringComparison.OrdinalIgnoreCase))
            {
                file = files[idx];
                return true;
            }
        }
        file = default;
        return false;
    }

    /// <summary>
    /// Resolve a raiz do programa dentro do pacote de programa: aceita raiz direta ("") ou "program/&lt;id&gt;" (ex: "program/1").
    /// </summary>
    public bool TryResolveProgramRoot(uint pkgRootDirIndex, out uint programRootDirIndex, out string programRootRelPath, out string? ambiguityError)
    {
        ambiguityError = null;
        if (HasExefsMain(pkgRootDirIndex))
        {
            programRootDirIndex = pkgRootDirIndex;
            programRootRelPath = "";
            return true;
        }

        if (TryFindChildDir(pkgRootDirIndex, "program", out uint programDir))
        {
            var candidates = new List<(uint DirIdx, string RelPath)>();
            foreach (var (subName, subIdx, isDir) in EnumerateChildren(programDir))
            {
                if (isDir && HasExefsMain((uint)subIdx))
                    candidates.Add(((uint)subIdx, $"program/{subName}"));
            }

            if (candidates.Count == 1)
            {
                programRootDirIndex = candidates[0].DirIdx;
                programRootRelPath = candidates[0].RelPath;
                return true;
            }

            if (candidates.Count > 1)
            {
                ambiguityError = $"Múltiplas raízes de programa encontradas sob 'program/': {string.Join(", ", candidates.Select(c => c.RelPath))}.";
                programRootDirIndex = 0;
                programRootRelPath = "";
                return false;
            }
        }

        programRootDirIndex = 0;
        programRootRelPath = "";
        return false;
    }

    bool HasExefsMain(uint dirIndex) =>
        TryFindChildDir(dirIndex, "exefs", out uint exefsDir) &&
        TryFindChildFile(exefsDir, "main", out _);

    public (string? Version, string? Title, string? Publisher) ReadPackageTlvMetadata(int pkgSlot)
    {
        var pkg = packages[pkgSlot];
        if (pkg.MetaBytes == 0) return (null, null, null);

        stream.Position = checked((long)pkg.MetaOffset);
        byte[] meta = new byte[pkg.MetaBytes];
        ReadExact(stream, meta);

        string? ver = null, title = null, pub = null;
        int pos = 0;
        while (pos < meta.Length)
        {
            if (meta.Length - pos < 8)
                throw new InvalidDataException($"Registro TLV truncado nos metadados do pacote slot {pkgSlot}.");
            uint tag = BinaryPrimitives.ReadUInt32LittleEndian(meta.AsSpan(pos, 4));
            uint len = BinaryPrimitives.ReadUInt32LittleEndian(meta.AsSpan(pos + 4, 4));
            int start = pos + 8;
            if ((ulong)start + len > (ulong)meta.Length)
                throw new InvalidDataException($"Registro TLV 0x{tag:X} excede os limites dos metadados do pacote slot {pkgSlot}.");

            if (tag == 4) ver = StrictUtf8.GetString(meta, start, checked((int)len)).Trim();
            else if (tag == 5) title = StrictUtf8.GetString(meta, start, checked((int)len)).Trim();
            else if (tag == 6) pub = StrictUtf8.GetString(meta, start, checked((int)len)).Trim();

            pos = checked((int)(start + len));
        }

        return (ver, title, pub);
    }

    /// <summary>
    /// Inspeciona integralmente um NUP do Xenoblade Chronicles 3 sem extrair nada para disco.
    /// Verifica raízes, control.nacp (evitando Acd_1), versão, main.npdm, módulos NSO, índice 9 e DLCs.
    /// </summary>
    public NupInspectionReport InspectXc3(bool verifyInMemory = true, bool strictVersionMatch = true)
    {
        var diagnostics = new List<InspectionDiagnostic>();
        var verifiedHeaders = new List<VerifiedHeaderEntry>();

        // 1. Localizar o pacote de programa independentemente da ordem dos slots no TOC
        var programCandidates = packages.Where(p => p.Kind == 1).ToList();
        if (programCandidates.Count == 0)
        {
            // Fallback: detectar pacote que contenha exefs/main (útil se kind=0 em NUP sintético)
            foreach (var p in packages)
            {
                if (TryResolveProgramRoot(p.RootDirIndex, out _, out _, out _))
                    programCandidates.Add(p);
            }
        }

        if (programCandidates.Count == 0)
        {
            diagnostics.Add(new InspectionDiagnostic(
                "XC3_NO_PROGRAM_PACKAGE",
                DiagnosticSeverity.Error,
                "Nenhum pacote de programa (kind=1 com exefs/main) foi encontrado no arquivo .nup."));
            return BuildPartialReport(diagnostics, verifiedHeaders);
        }

        if (programCandidates.Count > 1)
        {
            diagnostics.Add(new InspectionDiagnostic(
                "XC3_MULTIPLE_PROGRAM_PACKAGES",
                DiagnosticSeverity.Error,
                $"Encontrados múltiplos pacotes de programa no .nup: {string.Join(", ", programCandidates.Select(p => $"{p.TitleId:X16} (slot {p.Slot})"))}."));
            return BuildPartialReport(diagnostics, verifiedHeaders);
        }

        var progPkg = programCandidates[0];
        if (progPkg.TitleId != Xc3GameSpec.ProgramTitleId)
        {
            diagnostics.Add(new InspectionDiagnostic(
                "XC3_UNEXPECTED_PROGRAM_TITLE_ID",
                DiagnosticSeverity.Error,
                $"Title ID do programa ({progPkg.TitleId:X16}) não corresponde a Xenoblade Chronicles 3 – Nintendo Switch 2 Edition ({Xc3GameSpec.ProgramTitleIdHex})."));
        }

        if (!TryResolveProgramRoot(progPkg.RootDirIndex, out uint programRootDir, out string programRootRel, out string? rootAmbErr))
        {
            diagnostics.Add(new InspectionDiagnostic(
                "XC3_PROGRAM_ROOT_NOT_FOUND",
                DiagnosticSeverity.Error,
                rootAmbErr ?? $"Não foi possível localizar a raiz do programa (exefs/main) no pacote {progPkg.TitleId:X16} (slot {progPkg.Slot})."));
            return BuildPartialReport(diagnostics, verifiedHeaders, progPkg);
        }

        var (tlvVersion, tlvTitle, tlvPublisher) = ReadPackageTlvMetadata(progPkg.Slot);

        // 2. Verificar se há necessidade de Zstd para arquivos comprimidos usados na inspeção
        bool anyCompressedInProgram = EnumerateFilesRecursive(programRootDir).Any(f => f.File.Compression == 1);
        if (verifyInMemory && anyCompressedInProgram && !ZstdAvailable)
        {
            diagnostics.Add(new InspectionDiagnostic(
                "XC3_ZSTD_UNAVAILABLE",
                DiagnosticSeverity.Error,
                "Biblioteca nativa libzstd.dll não encontrada; não é possível descomprimir e verificar control.nacp e módulos em memória.",
                "Defina XC3_ZSTD_PATH ou coloque libzstd.dll junto ao executável."));
        }

        // 3. Ler control/control.nacp estritamente na raiz do programa (nunca confundir com Acd_1/control.nacp)
        ControlNacpInspection? controlInfo = null;
        if (!TryFindChildDir(programRootDir, "control", out uint controlDir))
        {
            diagnostics.Add(new InspectionDiagnostic(
                "XC3_CONTROL_DIR_MISSING",
                DiagnosticSeverity.Error,
                $"Pasta '{JoinRel(programRootRel, "control")}' ausente na raiz do programa."));
        }
        else
        {
            var auxControls = new List<string>();
            foreach (var entry in EnumerateFilesRecursive(controlDir, JoinRel(programRootRel, "control")))
            {
                if (entry.File.Name.Equals("control.nacp", StringComparison.OrdinalIgnoreCase) &&
                    !entry.RelativePath.Equals(JoinRel(programRootRel, "control/control.nacp"), StringComparison.OrdinalIgnoreCase))
                {
                    auxControls.Add(entry.RelativePath);
                }
            }

            if (!TryFindChildFile(controlDir, "control.nacp", out var nacpFile))
            {
                diagnostics.Add(new InspectionDiagnostic(
                    "XC3_CONTROL_NACP_MISSING",
                    DiagnosticSeverity.Error,
                    $"Arquivo obrigatório '{JoinRel(programRootRel, "control/control.nacp")}' ausente. Controles auxiliares (como Acd_1/control.nacp) não são aceitos como controle principal."));
            }
            else if (nacpFile.RawSize != NacpSize)
            {
                diagnostics.Add(new InspectionDiagnostic(
                    "XC3_CONTROL_NACP_BAD_SIZE",
                    DiagnosticSeverity.Error,
                    $"Tamanho inválido de control.nacp: {nacpFile.RawSize} bytes (esperado {NacpSize})."));
            }
            else if (!verifyInMemory || (nacpFile.Compression == 1 && !ZstdAvailable))
            {
                controlInfo = new ControlNacpInspection(
                    NupPath: JoinRel(programRootRel, "control/control.nacp"),
                    RawBytes: nacpFile.RawSize,
                    Sha256: nacpFile.Sha256Hex,
                    DisplayVersion: tlvVersion ?? "",
                    Title: tlvTitle ?? "",
                    Publisher: tlvPublisher ?? "",
                    LanguageSlot: -1,
                    AddonBaseId: 0,
                    AddonBaseIdHex: "",
                    SaveDataOwnerId: 0,
                    SaveDataOwnerIdHex: "",
                    PresenceGroupId: 0,
                    PresenceGroupIdHex: "",
                    AuxiliaryControlPaths: auxControls.OrderBy(x => x, StringComparer.Ordinal).ToArray()
                );
            }
            else
            {
                byte[] nacpBytes = ExtractFileToBytes(nacpFile.Index, out string nacpSha);
                controlInfo = ParseControlNacp(
                    JoinRel(programRootRel, "control/control.nacp"),
                    nacpBytes,
                    nacpSha,
                    auxControls.OrderBy(x => x, StringComparer.Ordinal).ToArray());

                verifiedHeaders.Add(new VerifiedHeaderEntry(
                    progPkg.Slot, controlInfo.NupPath, nacpFile.RawSize, nacpSha, DisplayVersion: controlInfo.DisplayVersion));

                if (!string.IsNullOrEmpty(tlvVersion) &&
                    !string.Equals(controlInfo.DisplayVersion, tlvVersion, StringComparison.Ordinal))
                {
                    diagnostics.Add(new InspectionDiagnostic(
                        "XC3_VERSION_MISMATCH_TLV",
                        DiagnosticSeverity.Error,
                        $"Divergência de versão entre control.nacp ('{controlInfo.DisplayVersion}') e metadados TLV do pacote ('{tlvVersion}')."));
                }

                if (strictVersionMatch &&
                    !string.Equals(controlInfo.DisplayVersion, Xc3GameSpec.ExpectedDisplayVersion, StringComparison.Ordinal))
                {
                    diagnostics.Add(new InspectionDiagnostic(
                        "XC3_UNSUPPORTED_VERSION",
                        DiagnosticSeverity.Error,
                        $"Versão do jogo '{controlInfo.DisplayVersion}' diverge da versão esperada '{Xc3GameSpec.ExpectedDisplayVersion}' para este perfil do XC3."));
                }

                ulong expectedSw1AddonBase = (((progPkg.TitleId & 0x00FFFFFFFFFFFFFFUL) | 0x0100000000000000UL) & ~0xFFFUL) + 0x1000UL;
                ulong expectedNativeAddonBase = (progPkg.TitleId & ~0xFFFUL) + 0x1000UL;
                if (controlInfo.AddonBaseId != 0 &&
                    controlInfo.AddonBaseId != expectedSw1AddonBase &&
                    controlInfo.AddonBaseId != expectedNativeAddonBase)
                {
                    diagnostics.Add(new InspectionDiagnostic(
                        "XC3_ADDON_BASE_MISMATCH",
                        DiagnosticSeverity.Error,
                        $"AddOnContentBaseId do control.nacp ({controlInfo.AddonBaseIdHex}) não corresponde ao programa {progPkg.TitleId:X16}."));
                }

                // Verifica também controles auxiliares (ex: Acd_1/control.nacp) apenas para integridade/auditoria
                foreach (var auxPath in controlInfo.AuxiliaryControlPaths)
                {
                    if (TryFindFileByPath(progPkg.RootDirIndex, auxPath, out var auxFile) &&
                        auxFile.RawSize <= MaxInMemoryVerifyBytes &&
                        (auxFile.Compression == 0 || ZstdAvailable))
                    {
                        byte[] auxData = ExtractFileToBytes(auxFile.Index, out string auxSha);
                        verifiedHeaders.Add(new VerifiedHeaderEntry(progPkg.Slot, auxPath, auxFile.RawSize, auxSha));
                        if (auxData.Length == NacpSize)
                        {
                            string auxVer = ReadNullTerminatedUtf8(auxData, 0x3060, 0x10);
                            if (!string.IsNullOrEmpty(auxVer) && auxVer != controlInfo.DisplayVersion)
                            {
                                diagnostics.Add(new InspectionDiagnostic(
                                    "XC3_AUX_CONTROL_VERSION_DIFF",
                                    DiagnosticSeverity.Warning,
                                    $"Controle auxiliar '{auxPath}' reporta versão '{auxVer}', diferente do controle principal '{controlInfo.DisplayVersion}'."));
                            }
                        }
                    }
                }
            }
        }

        // 4. Verificar exefs (main.npdm e os 7 módulos NSO)
        var modules = new List<ModuleInspection>();
        ulong? npdmProgramId = null;
        string? npdmSha = null;

        if (!TryFindChildDir(programRootDir, "exefs", out uint exefsDir))
        {
            diagnostics.Add(new InspectionDiagnostic(
                "XC3_EXEFS_MISSING",
                DiagnosticSeverity.Error,
                $"Pasta '{JoinRel(programRootRel, "exefs")}' ausente no pacote do programa."));
        }
        else
        {
            if (!TryFindChildFile(exefsDir, "main.npdm", out var npdmFile))
            {
                diagnostics.Add(new InspectionDiagnostic(
                    "XC3_MAIN_NPDM_MISSING",
                    DiagnosticSeverity.Error,
                    $"Arquivo obrigatório '{JoinRel(programRootRel, "exefs/main.npdm")}' ausente."));
            }
            else if (verifyInMemory && (npdmFile.Compression == 0 || ZstdAvailable))
            {
                byte[] npdmBytes = ExtractFileToBytes(npdmFile.Index, out string sha);
                npdmSha = sha;
                string npdmPath = JoinRel(programRootRel, "exefs/main.npdm");
                verifiedHeaders.Add(new VerifiedHeaderEntry(progPkg.Slot, npdmPath, npdmFile.RawSize, sha));

                if (!TryParseNpdmProgramId(npdmBytes, out ulong parsedPid, out string? npdmErr))
                {
                    diagnostics.Add(new InspectionDiagnostic(
                        "XC3_MAIN_NPDM_INVALID",
                        DiagnosticSeverity.Error,
                        $"main.npdm inválido: {npdmErr}"));
                }
                else
                {
                    npdmProgramId = parsedPid;
                    if (parsedPid != progPkg.TitleId)
                    {
                        diagnostics.Add(new InspectionDiagnostic(
                            "XC3_NPDM_PROGRAM_ID_MISMATCH",
                            DiagnosticSeverity.Error,
                            $"ProgramId em main.npdm ({parsedPid:X16}) diverge do Title ID do pacote ({progPkg.TitleId:X16})."));
                    }
                }
            }

            var exefsFiles = EnumerateChildren(exefsDir)
                .Where(c => !c.IsDir)
                .ToDictionary(c => c.Name, c => files[c.Index], StringComparer.OrdinalIgnoreCase);

            foreach (string modName in Xc3GameSpec.RequiredNsoModules)
            {
                if (!exefsFiles.TryGetValue(modName, out var modFile))
                {
                    diagnostics.Add(new InspectionDiagnostic(
                        "XC3_REQUIRED_MODULE_MISSING",
                        DiagnosticSeverity.Error,
                        $"Módulo NSO obrigatório ausente em '{JoinRel(programRootRel, "exefs")}': {modName}."));
                    continue;
                }

                bool isBypass = Xc3GameSpec.HostBypassModules.Contains(modName);
                string nupModPath = JoinRel(programRootRel, $"exefs/{modName}");
                string installRelPath = isBypass ? $"exefs_host_bypass/{modName}" : $"exefs/{modName}";
                string? buildId = null;
                bool verified = false;

                if (verifyInMemory && modFile.RawSize <= MaxInMemoryVerifyBytes && (modFile.Compression == 0 || ZstdAvailable))
                {
                    byte[] modData = ExtractFileToBytes(modFile.Index, out string modSha);
                    if (modData.Length < 0x60 ||
                        modData[0] != (byte)'N' || modData[1] != (byte)'S' || modData[2] != (byte)'O' || modData[3] != (byte)'0')
                    {
                        diagnostics.Add(new InspectionDiagnostic(
                            "XC3_INVALID_NSO_MODULE",
                            DiagnosticSeverity.Error,
                            $"Módulo '{nupModPath}' não possui cabeçalho NSO0 válido."));
                    }
                    else
                    {
                        buildId = Convert.ToHexString(modData.AsSpan(0x40, 32)).ToLowerInvariant();
                        verified = true;
                        verifiedHeaders.Add(new VerifiedHeaderEntry(progPkg.Slot, nupModPath, modFile.RawSize, modSha, BuildId: buildId));
                    }
                }

                modules.Add(new ModuleInspection(
                    Name: modName,
                    NupPath: nupModPath,
                    InstallRelativePath: installRelPath,
                    IsHostBypass: isBypass,
                    RawBytes: modFile.RawSize,
                    StoredBytes: modFile.StoredSize,
                    Compression: modFile.Compression,
                    Sha256: modFile.Sha256Hex,
                    BuildId: buildId,
                    VerifiedInMemory: verified
                ));
            }
        }

        // 5. Verificar romfs do programa (no XC3 SW2 contém dummy.bin)
        int progRomfsFiles = 0;
        ulong progRomfsBytes = 0;
        var progRomfsKeyFiles = new List<string>();
        if (TryFindChildDir(programRootDir, "romfs", out uint progRomfsDir))
        {
            foreach (var entry in EnumerateFilesRecursive(progRomfsDir, JoinRel(programRootRel, "romfs")))
            {
                progRomfsFiles++;
                progRomfsBytes += entry.File.RawSize;
                progRomfsKeyFiles.Add(entry.RelativePath);
                if (verifyInMemory && entry.File.Name.Equals("dummy.bin", StringComparison.OrdinalIgnoreCase) &&
                    entry.File.RawSize <= MaxInMemoryVerifyBytes && (entry.File.Compression == 0 || ZstdAvailable))
                {
                    ExtractFileToBytes(entry.File.Index, out string sha);
                    verifiedHeaders.Add(new VerifiedHeaderEntry(progPkg.Slot, entry.RelativePath, entry.File.RawSize, sha));
                }
            }
        }

        // 6. Mapear todos os pacotes (independente da ordem dos slots) e verificar colisões de índice lógico
        var pkgInspections = new List<PackageInspection>(packages.Length);
        var addonMounts = new List<MountEntry>();
        var seenAddonIndices = new Dictionary<uint, PackageRec>();
        PackageInspection? index9Pkg = null;
        HashSet<string>? index9FileSet = null;
        ulong totalLogical = 0;
        ulong estOutput = 0;

        foreach (var pkg in packages)
        {
            var pkgFiles = EnumerateFilesRecursive(pkg.RootDirIndex).ToList();
            ulong pLogical = 0;
            ulong pStored = 0;
            var archives = new List<ArchiveSummary>();

            foreach (var entry in pkgFiles)
            {
                pLogical += entry.File.RawSize;
                pStored += entry.File.StoredSize;
                if (entry.RelativePath.EndsWith(".ard", StringComparison.OrdinalIgnoreCase))
                    archives.Add(new ArchiveSummary(entry.RelativePath, entry.File.RawSize, entry.File.Sha256Hex));
            }

            totalLogical += pLogical;

            bool isProgram = pkg.Slot == progPkg.Slot;
            uint? logicalAddonIdx = null;
            string role;

            if (isProgram)
            {
                role = "program";
                // Programa + reserva para AOT/stub
                estOutput += pLogical + 256UL * 1024UL * 1024UL;
            }
            else
            {
                if (!Xc3GameSpec.TryComputeAddonIndex(progPkg.TitleId, pkg.TitleId, out uint idx))
                {
                    diagnostics.Add(new InspectionDiagnostic(
                        "XC3_UNMAPPED_ADDON_TITLE_ID",
                        DiagnosticSeverity.Error,
                        $"Pacote adicional no slot {pkg.Slot} ({pkg.TitleId:X16}) não pertence à família de Add-Ons do programa {progPkg.TitleId:X16}."));
                    role = "unmapped";
                }
                else
                {
                    logicalAddonIdx = idx;
                    role = Xc3GameSpec.ClassifyAddonRole(idx);

                    if (seenAddonIndices.TryGetValue(idx, out var prevPkg))
                    {
                        diagnostics.Add(new InspectionDiagnostic(
                            "XC3_DUPLICATE_ADDON_INDEX",
                            DiagnosticSeverity.Error,
                            $"Colisão de índice lógico de montagem {idx}: pacotes {prevPkg.TitleId:X16} (slot {prevPkg.Slot}) e {pkg.TitleId:X16} (slot {pkg.Slot})."));
                    }
                    else
                    {
                        seenAddonIndices[idx] = pkg;
                    }

                    bool hasRomfs = TryFindChildDir(pkg.RootDirIndex, "romfs", out uint addonRomfsDir);
                    if (!hasRomfs)
                    {
                        diagnostics.Add(new InspectionDiagnostic(
                            "XC3_ADDON_ROMFS_MISSING",
                            DiagnosticSeverity.Error,
                            $"Pacote Add-On {pkg.TitleId:X16} (slot {pkg.Slot}, índice lógico {idx}) não possui diretório 'romfs/'."));
                    }
                    else
                    {
                        int romFileCount = 0;
                        ulong romBytes = 0;
                        var keyFiles = new List<string>();
                        foreach (var entry in EnumerateFilesRecursive(addonRomfsDir, "romfs"))
                        {
                            romFileCount++;
                            romBytes += entry.File.RawSize;
                            if (entry.RelativePath.EndsWith(".arh", StringComparison.OrdinalIgnoreCase) ||
                                entry.RelativePath.EndsWith(".ard", StringComparison.OrdinalIgnoreCase))
                            {
                                keyFiles.Add(entry.RelativePath);
                            }
                        }

                        // Verifica headers leves (.arh e .cnmt) em memória
                        if (verifyInMemory)
                        {
                            foreach (var entry in pkgFiles)
                            {
                                if ((entry.RelativePath.EndsWith(".arh", StringComparison.OrdinalIgnoreCase) ||
                                     entry.RelativePath.EndsWith(".cnmt", StringComparison.OrdinalIgnoreCase)) &&
                                    entry.File.RawSize <= MaxInMemoryVerifyBytes &&
                                    (entry.File.Compression == 0 || ZstdAvailable))
                                {
                                    ExtractFileToBytes(entry.File.Index, out string sha);
                                    verifiedHeaders.Add(new VerifiedHeaderEntry(pkg.Slot, entry.RelativePath, entry.File.RawSize, sha));
                                }
                            }
                        }

                        // Estimativa de imagem Horizon RomFS (~1% + mínimo 64 KiB para cabeçalho/alinhamento)
                        estOutput += romBytes + Math.Max(65536UL, romBytes / 100UL);

                        addonMounts.Add(new MountEntry(
                            MountId: $"addon_{idx}",
                            Kind: "addon_romfs",
                            LogicalIndex: idx,
                            NupSlot: pkg.Slot,
                            TitleId: pkg.TitleId,
                            TitleIdHex: $"{pkg.TitleId:X16}",
                            Role: role,
                            SourceSubpath: "romfs",
                            TargetRelativePath: $"addons/{pkg.TitleId:x16}.romfs",
                            FileCount: romFileCount,
                            LogicalBytes: romBytes,
                            KeyFiles: keyFiles.OrderBy(k => k, StringComparer.Ordinal).ToArray()
                        ));
                    }
                }
            }

            var pkgInsp = new PackageInspection(
                NupSlot: pkg.Slot,
                TitleId: pkg.TitleId,
                TitleIdHex: $"{pkg.TitleId:X16}",
                Kind: pkg.Kind,
                RawVersion: pkg.RawVersion,
                RootDirIndex: pkg.RootDirIndex,
                FileCount: pkgFiles.Count,
                LogicalBytes: pLogical,
                StoredBytes: pStored,
                IsProgram: isProgram,
                LogicalAddonIndex: logicalAddonIdx,
                Role: role,
                Archives: archives.OrderBy(a => a.NupPath, StringComparer.Ordinal).ToArray()
            );
            pkgInspections.Add(pkgInsp);

            if (logicalAddonIdx == Xc3GameSpec.BaseContentAddonIndex)
            {
                index9Pkg = pkgInsp;
                index9FileSet = pkgFiles.Select(f => f.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
        }

        // 7. Verificação obrigatória do conteúdo de Índice 9 (010074F013263009)
        if (index9Pkg == null)
        {
            string foundIndices = seenAddonIndices.Count == 0
                ? "nenhum Add-On encontrado"
                : string.Join(", ", seenAddonIndices.Keys.OrderBy(k => k).Select(k => $"índice {k} ({seenAddonIndices[k].TitleId:X16})"));

            diagnostics.Add(new InspectionDiagnostic(
                "XC3_MISSING_INDEX9_BASE_CONTENT",
                DiagnosticSeverity.Error,
                $"Conteúdo obrigatório de índice lógico 9 ({Xc3GameSpec.BaseContentAddonTitleId:X16}) ausente no pacote .nup. " +
                $"Em Xenoblade Chronicles 3 Switch 2 Edition, '{JoinRel(programRootRel, "romfs")}' contém apenas dummy.bin ({progRomfsBytes} B); " +
                $"os arquivos principais do jogo (bf3.arh e bf3.ard) vivem no conteúdo adicional de índice 9. Encontrados: {foundIndices}.",
                "Forneça um pacote .nup completo que inclua o conteúdo adicional 010074F013263009 (índice 9) antes de instalar ou compilar."));
        }
        else
        {
            foreach (string reqFile in Xc3GameSpec.RequiredIndex9Files)
            {
                if (index9FileSet == null || !index9FileSet.Contains(reqFile))
                {
                    diagnostics.Add(new InspectionDiagnostic(
                        "XC3_INDEX9_MISSING_REQUIRED_FILE",
                        DiagnosticSeverity.Error,
                        $"O pacote de índice lógico 9 ({index9Pkg.TitleIdHex}, slot {index9Pkg.NupSlot}) não contém o arquivo obrigatório '{reqFile}'.",
                        "Verifique a integridade do dump do conteúdo adicional 010074F013263009 antes de prosseguir."));
                }
            }
        }

        // 8. Avisar se algum DLC conhecido (1..4) estiver ausente (não bloqueante se o usuário tiver só base+9, mas informativo)
        var missingDlcs = Xc3GameSpec.KnownDlcIndices.Where(idx => !seenAddonIndices.ContainsKey(idx)).ToArray();
        if (missingDlcs.Length > 0)
        {
            diagnostics.Add(new InspectionDiagnostic(
                "XC3_OPTIONAL_DLC_ABSENT",
                DiagnosticSeverity.Warning,
                $"DLCs não presentes neste .nup (índices lógicos): {string.Join(", ", missingDlcs)}. A instalação base com índice 9 continua possível, mas conteúdos dessas expansões ficarão indisponíveis."));
        }

        // 9. Montar Manifesto de Montagens determinístico (ordenado por índice lógico, independente da ordem dos slots!)
        var orderedMounts = new List<MountEntry>
        {
            new MountEntry(
                MountId: "program_romfs",
                Kind: "program_romfs",
                LogicalIndex: null,
                NupSlot: progPkg.Slot,
                TitleId: progPkg.TitleId,
                TitleIdHex: $"{progPkg.TitleId:X16}",
                Role: "program_romfs",
                SourceSubpath: JoinRel(programRootRel, "romfs"),
                TargetRelativePath: "romfs",
                FileCount: progRomfsFiles,
                LogicalBytes: progRomfsBytes,
                KeyFiles: progRomfsKeyFiles.OrderBy(x => x, StringComparer.Ordinal).ToArray()
            )
        };
        orderedMounts.AddRange(addonMounts.OrderBy(m => m.LogicalIndex ?? uint.MaxValue));

        MountManifest? manifest = null;
        if (controlInfo != null && !diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
        {
            manifest = new MountManifest(
                SchemaVersion: "xc3-mount-manifest/1",
                SourceFileName: Path.GetFileName(FilePath),
                SourceBytes: fileLength,
                TocSha256: TocSha256Hex,
                ProgramTitleId: progPkg.TitleId,
                ProgramTitleIdHex: $"{progPkg.TitleId:X16}",
                ProgramNupSlot: progPkg.Slot,
                ProgramRoot: programRootRel,
                DisplayVersion: controlInfo.DisplayVersion,
                ControlNacpPath: controlInfo.NupPath,
                ControlNacpSha256: controlInfo.Sha256,
                NpdmProgramId: npdmProgramId ?? progPkg.TitleId,
                NpdmProgramIdHex: $"{(npdmProgramId ?? progPkg.TitleId):X16}",
                Title: !string.IsNullOrWhiteSpace(tlvTitle) ? tlvTitle : controlInfo.Title,
                Publisher: !string.IsNullOrWhiteSpace(tlvPublisher) ? tlvPublisher : controlInfo.Publisher,
                Modules: modules.ToArray(),
                Mounts: orderedMounts.ToArray()
            );
        }

        return new NupInspectionReport(
            NupPath: FilePath,
            NupFileBytes: fileLength,
            TocSha256: TocSha256Hex,
            DirectoryCount: DirCount,
            FileCount: FileCount,
            DistinctExtentCount: DistinctExtentCount,
            TotalLogicalBytes: totalLogical,
            EstimatedOutputBytes: estOutput,
            ZstdAvailable: ZstdAvailable,
            ZstdPath: ZstdPath,
            ProgramNupSlot: progPkg.Slot,
            ProgramTitleId: progPkg.TitleId,
            ProgramTitleIdHex: $"{progPkg.TitleId:X16}",
            ProgramRoot: programRootRel,
            TlvVersion: tlvVersion,
            TlvTitle: tlvTitle,
            TlvPublisher: tlvPublisher,
            Control: controlInfo,
            NpdmProgramId: npdmProgramId,
            NpdmProgramIdHex: npdmProgramId.HasValue ? $"{npdmProgramId.Value:X16}" : null,
            NpdmSha256: npdmSha,
            Modules: modules.ToArray(),
            Packages: pkgInspections.ToArray(),
            Manifest: manifest,
            VerifiedHeaders: verifiedHeaders.OrderBy(v => v.NupSlot).ThenBy(v => v.NupPath, StringComparer.Ordinal).ToArray(),
            Diagnostics: diagnostics.ToArray()
        );
    }

    NupInspectionReport BuildPartialReport(
        List<InspectionDiagnostic> diagnostics,
        List<VerifiedHeaderEntry> verifiedHeaders,
        PackageRec? progPkg = null)
    {
        ulong tid = progPkg?.TitleId ?? 0;
        return new NupInspectionReport(
            NupPath: FilePath,
            NupFileBytes: fileLength,
            TocSha256: TocSha256Hex,
            DirectoryCount: DirCount,
            FileCount: FileCount,
            DistinctExtentCount: DistinctExtentCount,
            TotalLogicalBytes: 0,
            EstimatedOutputBytes: 0,
            ZstdAvailable: ZstdAvailable,
            ZstdPath: ZstdPath,
            ProgramNupSlot: progPkg?.Slot ?? -1,
            ProgramTitleId: tid,
            ProgramTitleIdHex: $"{tid:X16}",
            ProgramRoot: "",
            TlvVersion: null,
            TlvTitle: null,
            TlvPublisher: null,
            Control: null,
            NpdmProgramId: null,
            NpdmProgramIdHex: null,
            NpdmSha256: null,
            Modules: [],
            Packages: [],
            Manifest: null,
            VerifiedHeaders: verifiedHeaders.ToArray(),
            Diagnostics: diagnostics.ToArray()
        );
    }

    bool TryFindFileByPath(uint rootDirIndex, string relPath, out FileRec file)
    {
        string[] parts = relPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        uint cur = rootDirIndex;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (!TryFindChildDir(cur, parts[i], out cur))
            {
                file = default;
                return false;
            }
        }
        if (parts.Length == 0)
        {
            file = default;
            return false;
        }
        return TryFindChildFile(cur, parts[^1], out file);
    }

    public byte[] ExtractFileToBytes(int fileIndex, out string sha256Hex, CancellationToken ct = default)
    {
        var rec = files[fileIndex];
        if (rec.RawSize > 256UL * 1024UL * 1024UL)
            throw new InvalidOperationException($"Arquivo '{rec.Name}' ({rec.RawSize} B) é grande demais para leitura em memória.");
        using var ms = new MemoryStream(checked((int)rec.RawSize));
        var (_, sha) = ExtractFileToStream(fileIndex, ms, null, ct);
        sha256Hex = sha;
        return ms.ToArray();
    }

    public (long BytesWritten, string Sha256Hex) ExtractFileToStream(
        int fileIndex,
        Stream output,
        Action<long>? onBytesDelta = null,
        CancellationToken ct = default)
    {
        var rec = files[fileIndex];
        if (rec.StoredSize > 0 && (rec.BlobOffset > (ulong)fileLength || rec.StoredSize > (ulong)fileLength - rec.BlobOffset))
            throw new InvalidDataException($"Arquivo '{rec.Name}' fora dos limites do .nup.");

        if (rec.StoredSize > 0)
            stream.Position = checked((long)rec.BlobOffset);

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long written = 0;

        if (rec.Compression == 0)
        {
            if (rec.StoredSize > 0)
            {
                int bufSize = (int)Math.Min((ulong)StreamChunkBytes, Math.Max(4096UL, rec.StoredSize));
                byte[] buf = new byte[bufSize];
                ulong rem = rec.StoredSize;
                while (rem > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    int toRead = (int)Math.Min((ulong)buf.Length, rem);
                    int got = stream.Read(buf, 0, toRead);
                    if (got <= 0)
                        throw new EndOfStreamException($"EOF inesperado ao ler '{rec.Name}'.");
                    output.Write(buf, 0, got);
                    hasher.AppendData(buf, 0, got);
                    written += got;
                    rem -= (ulong)got;
                    onBytesDelta?.Invoke(got);
                }
            }
        }
        else if (rec.Compression == 1)
        {
            if (zstd == null)
                throw new InvalidOperationException("Biblioteca nativa libzstd.dll não encontrada para descompressão Zstd.");

            if (rec.RawSize <= 16UL * 1024UL * 1024UL)
            {
                ct.ThrowIfCancellationRequested();
                byte[] src = new byte[checked((int)rec.StoredSize)];
                ReadExact(stream, src);
                byte[] dst = new byte[checked((int)rec.RawSize)];
                nuint ret = zstd.Decompress(dst, src);
                if (zstd.IsError(ret) || ret != (nuint)rec.RawSize)
                    throw new InvalidDataException($"Erro Zstd ao descomprimir '{rec.Name}' ({zstd.GetErrorName(ret)}, esperado={rec.RawSize}).");
                output.Write(dst, 0, dst.Length);
                hasher.AppendData(dst, 0, dst.Length);
                written = dst.Length;
                onBytesDelta?.Invoke(written);
            }
            else
            {
                if (dstream == IntPtr.Zero) dstream = zstd.CreateDStream();
                zstd.InitDStream(dstream);

                byte[] inArr = new byte[StreamChunkBytes];
                byte[] outArr = new byte[StreamChunkBytes];
                ulong rem = rec.StoredSize;
                bool frameFinished = false;

                var inPin = GCHandle.Alloc(inArr, GCHandleType.Pinned);
                var outPin = GCHandle.Alloc(outArr, GCHandleType.Pinned);
                try
                {
                    var inBuf = new ZstdNative.ZstdInBuffer { Src = inPin.AddrOfPinnedObject(), Size = 0, Pos = 0 };
                    while ((ulong)written < rec.RawSize || !frameFinished)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (inBuf.Pos == inBuf.Size)
                        {
                            int toRead = (int)Math.Min((ulong)inArr.Length, rem);
                            if (toRead <= 0)
                            {
                                if (frameFinished && (ulong)written == rec.RawSize) break;
                                throw new EndOfStreamException($"EOF inesperado no fluxo Zstd de '{rec.Name}'.");
                            }
                            ReadExact(stream, inArr.AsSpan(0, toRead));
                            rem -= (ulong)toRead;
                            inBuf.Size = (nuint)toRead;
                            inBuf.Pos = 0;
                        }

                        var outBuf = new ZstdNative.ZstdOutBuffer { Dst = outPin.AddrOfPinnedObject(), Size = (nuint)outArr.Length, Pos = 0 };
                        nuint ret = zstd.DecompressStream(dstream, ref outBuf, ref inBuf);
                        if (zstd.IsError(ret))
                            throw new InvalidDataException($"Erro Zstd streaming ao descomprimir '{rec.Name}': {zstd.GetErrorName(ret)}.");

                        int produced = checked((int)outBuf.Pos);
                        if (produced > 0)
                        {
                            if ((ulong)(written + produced) > rec.RawSize)
                                throw new InvalidDataException($"Fluxo Zstd de '{rec.Name}' excedeu rawSize ({rec.RawSize}).");
                            output.Write(outArr, 0, produced);
                            hasher.AppendData(outArr, 0, produced);
                            written += produced;
                            onBytesDelta?.Invoke(produced);
                        }

                        if (ret == 0)
                        {
                            frameFinished = true;
                            if (inBuf.Pos != inBuf.Size || rem != 0)
                                throw new InvalidDataException($"Dados excedentes após fim do frame Zstd em '{rec.Name}'.");
                            break;
                        }
                    }
                }
                finally
                {
                    inPin.Free();
                    outPin.Free();
                }
            }
        }
        else
        {
            throw new NotSupportedException($"Método de compressão NUP desconhecido: {rec.Compression} em '{rec.Name}'.");
        }

        byte[] actualSha = hasher.GetHashAndReset();
        if ((ulong)written != rec.RawSize || !actualSha.AsSpan().SequenceEqual(rec.Sha256))
            throw new InvalidDataException($"SHA-256 divergente em '{rec.Name}' (arquivo corrompido).");

        return (written, Convert.ToHexString(actualSha).ToLowerInvariant());
    }

    /// <summary>
    /// Constrói uma imagem determinística Horizon RomFS (.romfs) em fluxo único a partir de um pacote Add-On,
    /// calculando o SHA-256 da imagem em voo (sem reler gigabytes do disco).
    /// </summary>
    public RomfsBuildResult BuildAddonRomfs(
        int pkgSlot,
        uint logicalIndex,
        string outRomfsPath,
        Action<long>? onBytesDelta = null,
        CancellationToken ct = default)
    {
        var pkg = packages[pkgSlot];
        if (!TryFindChildDir(pkg.RootDirIndex, "romfs", out uint romfsDirIdx))
            throw new InvalidDataException($"Pacote Add-On {pkg.TitleId:X16} (slot {pkgSlot}) não contém diretório 'romfs/'.");

        return BuildRomfsImage(romfsDirIdx, $"{pkg.TitleId:x16}", logicalIndex, outRomfsPath, onBytesDelta, ct);
    }

    public RomfsBuildResult BuildRomfsImage(
        uint romfsDirIdx,
        string titleIdHexLower,
        uint logicalIndex,
        string outRomfsPath,
        Action<long>? onBytesDelta = null,
        CancellationToken ct = default)
    {
        var dirEntries = new List<RomDirEntry>();
        var fileEntries = new List<RomFileEntry>();

        int VisitDir(uint nupDi, int parentRomDi, byte[] nameBytes)
        {
            ct.ThrowIfCancellationRequested();
            int myDi = dirEntries.Count;
            dirEntries.Add(new RomDirEntry
            {
                Name = nameBytes,
                Parent = myDi > 0 ? parentRomDi : 0,
                FirstChild = uint.MaxValue,
                NextSib = uint.MaxValue,
                FirstFile = uint.MaxValue,
                HashNext = uint.MaxValue
            });

            var subDirs = new List<(string Name, uint NupDi)>();
            var subFiles = new List<(string Name, int FileIdx, ulong RawSize)>();

            foreach (var (name, idx, isDir) in EnumerateChildren(nupDi))
            {
                if (isDir) subDirs.Add((name, (uint)idx));
                else subFiles.Add((name, idx, files[idx].RawSize));
            }

            subDirs.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            subFiles.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));

            int prevF = -1;
            foreach (var (fn, fi, rsz) in subFiles)
            {
                int fIdx = fileEntries.Count;
                fileEntries.Add(new RomFileEntry
                {
                    Name = Encoding.UTF8.GetBytes(fn),
                    Parent = myDi,
                    NextSib = uint.MaxValue,
                    FileIndex = fi,
                    Size = rsz,
                    HashNext = uint.MaxValue
                });
                if (prevF < 0) dirEntries[myDi].FirstFile = (uint)fIdx;
                else fileEntries[prevF].NextSib = (uint)fIdx;
                prevF = fIdx;
            }

            int prevD = -1;
            foreach (var (dn, subDi) in subDirs)
            {
                int childRomDi = VisitDir(subDi, myDi, Encoding.UTF8.GetBytes(dn));
                if (prevD < 0) dirEntries[myDi].FirstChild = (uint)childRomDi;
                else dirEntries[prevD].NextSib = (uint)childRomDi;
                prevD = childRomDi;
            }
            return myDi;
        }

        VisitDir(romfsDirIdx, 0, Array.Empty<byte>());

        uint[] dirOffsets = new uint[dirEntries.Count];
        uint curDoff = 0;
        for (int i = 0; i < dirEntries.Count; i++)
        {
            dirEntries[i].MetaOff = curDoff;
            dirOffsets[i] = curDoff;
            curDoff += checked((uint)(24 + ((dirEntries[i].Name.Length + 3) & ~3)));
        }
        uint dirMetaSize = curDoff;

        uint[] fileOffsets = new uint[fileEntries.Count];
        uint curFoff = 0;
        ulong curDataRel = 0;
        for (int i = 0; i < fileEntries.Count; i++)
        {
            fileEntries[i].MetaOff = curFoff;
            fileOffsets[i] = curFoff;
            curDataRel = (curDataRel + 15UL) & ~15UL;
            fileEntries[i].DataRel = curDataRel;
            curDataRel += fileEntries[i].Size;
            curFoff += checked((uint)(32 + ((fileEntries[i].Name.Length + 3) & ~3)));
        }
        uint fileMetaSize = curFoff;

        uint dirHashCnt = RomfsBucketCount(dirEntries.Count);
        uint fileHashCnt = RomfsBucketCount(fileEntries.Count);
        uint[] dirHashTab = new uint[dirHashCnt];
        uint[] fileHashTab = new uint[fileHashCnt];
        Array.Fill(dirHashTab, uint.MaxValue);
        Array.Fill(fileHashTab, uint.MaxValue);

        for (int i = 0; i < dirEntries.Count; i++)
        {
            uint pOff = dirOffsets[dirEntries[i].Parent];
            uint h = RomfsHash(pOff, dirEntries[i].Name) % dirHashCnt;
            dirEntries[i].HashNext = dirHashTab[h];
            dirHashTab[h] = dirEntries[i].MetaOff;
        }

        for (int i = 0; i < fileEntries.Count; i++)
        {
            uint pOff = dirOffsets[fileEntries[i].Parent];
            uint h = RomfsHash(pOff, fileEntries[i].Name) % fileHashCnt;
            fileEntries[i].HashNext = fileHashTab[h];
            fileHashTab[h] = fileEntries[i].MetaOff;
        }

        byte[] dirMetaBuf = new byte[dirMetaSize];
        int dp = 0;
        foreach (var d in dirEntries)
        {
            uint pOff = dirOffsets[d.Parent];
            uint nsOff = d.NextSib == uint.MaxValue ? uint.MaxValue : dirOffsets[d.NextSib];
            uint fcOff = d.FirstChild == uint.MaxValue ? uint.MaxValue : dirOffsets[d.FirstChild];
            uint ffOff = d.FirstFile == uint.MaxValue ? uint.MaxValue : fileOffsets[d.FirstFile];
            BinaryPrimitives.WriteUInt32LittleEndian(dirMetaBuf.AsSpan(dp, 4), pOff);
            BinaryPrimitives.WriteUInt32LittleEndian(dirMetaBuf.AsSpan(dp + 4, 4), nsOff);
            BinaryPrimitives.WriteUInt32LittleEndian(dirMetaBuf.AsSpan(dp + 8, 4), fcOff);
            BinaryPrimitives.WriteUInt32LittleEndian(dirMetaBuf.AsSpan(dp + 12, 4), ffOff);
            BinaryPrimitives.WriteUInt32LittleEndian(dirMetaBuf.AsSpan(dp + 16, 4), d.HashNext);
            BinaryPrimitives.WriteUInt32LittleEndian(dirMetaBuf.AsSpan(dp + 20, 4), (uint)d.Name.Length);
            dp += 24;
            Buffer.BlockCopy(d.Name, 0, dirMetaBuf, dp, d.Name.Length);
            dp += (d.Name.Length + 3) & ~3;
        }

        byte[] fileMetaBuf = new byte[fileMetaSize];
        int fp = 0;
        foreach (var fe in fileEntries)
        {
            uint pOff = dirOffsets[fe.Parent];
            uint nsOff = fe.NextSib == uint.MaxValue ? uint.MaxValue : fileOffsets[fe.NextSib];
            BinaryPrimitives.WriteUInt32LittleEndian(fileMetaBuf.AsSpan(fp, 4), pOff);
            BinaryPrimitives.WriteUInt32LittleEndian(fileMetaBuf.AsSpan(fp + 4, 4), nsOff);
            BinaryPrimitives.WriteUInt64LittleEndian(fileMetaBuf.AsSpan(fp + 8, 8), fe.DataRel);
            BinaryPrimitives.WriteUInt64LittleEndian(fileMetaBuf.AsSpan(fp + 16, 8), fe.Size);
            BinaryPrimitives.WriteUInt32LittleEndian(fileMetaBuf.AsSpan(fp + 24, 4), fe.HashNext);
            BinaryPrimitives.WriteUInt32LittleEndian(fileMetaBuf.AsSpan(fp + 28, 4), (uint)fe.Name.Length);
            fp += 32;
            Buffer.BlockCopy(fe.Name, 0, fileMetaBuf, fp, fe.Name.Length);
            fp += (fe.Name.Length + 3) & ~3;
        }

        ulong off = 0x50;
        ulong dhOff = off, dhSz = (ulong)dirHashCnt * 4; off += dhSz;
        ulong dmOff = off, dmSz = dirMetaSize; off += dmSz;
        ulong fhOff = off, fhSz = (ulong)fileHashCnt * 4; off += fhSz;
        ulong fmOff = off, fmSz = fileMetaSize; off += fmSz;
        ulong dataOff = Math.Max(0x200UL, (off + 15UL) & ~15UL);

        byte[] header = new byte[0x50];
        ulong[] hdrVals = [0x50UL, dhOff, dhSz, dmOff, dmSz, fhOff, fhSz, fmOff, fmSz, dataOff];
        for (int i = 0; i < 10; i++)
            BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(i * 8, 8), hdrVals[i]);

        Directory.CreateDirectory(Path.GetDirectoryName(outRomfsPath)!);
        string tmpPath = outRomfsPath + ".part";
        byte[] zeros = new byte[512];
        string shaHex;
        long finalSize;

        try
        {
            using (var rawFs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 4 * 1024 * 1024))
            using (var hashingOut = new HashingWriteStream(rawFs))
            {
                hashingOut.Write(header);
                WriteUInt32Array(hashingOut, dirHashTab);
                hashingOut.Write(dirMetaBuf);
                WriteUInt32Array(hashingOut, fileHashTab);
                hashingOut.Write(fileMetaBuf);

                long padToData = checked((long)dataOff) - hashingOut.BytesWritten;
                while (padToData > 0)
                {
                    int chunk = (int)Math.Min(zeros.Length, padToData);
                    hashingOut.Write(zeros, 0, chunk);
                    padToData -= chunk;
                }

                ulong curRel = 0;
                foreach (var fe in fileEntries)
                {
                    ct.ThrowIfCancellationRequested();
                    ulong pad = fe.DataRel - curRel;
                    if (pad > 0)
                    {
                        hashingOut.Write(zeros, 0, checked((int)pad));
                        curRel += pad;
                    }
                    var (written, _) = ExtractFileToStream(fe.FileIndex, hashingOut, onBytesDelta, ct);
                    curRel += checked((ulong)written);
                }

                hashingOut.Flush();
                finalSize = hashingOut.BytesWritten;
                shaHex = hashingOut.FinalizeSha256Hex();
            }

            File.Move(tmpPath, outRomfsPath, overwrite: true);
            return new RomfsBuildResult(outRomfsPath, titleIdHexLower, logicalIndex, dirEntries.Count, fileEntries.Count, finalSize, shaHex);
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            throw;
        }
    }

    public static ControlNacpInspection ParseControlNacp(string nupPath, byte[] data, string shaHex, string[] auxControls)
    {
        if (data.Length != NacpSize)
            throw new InvalidDataException($"Tamanho inválido de control.nacp: {data.Length} B (esperado {NacpSize}).");

        // Ordem de preferência: EN-US (0), EN-GB (1), depois qualquer outro slot preenchido
        int chosenSlot = -1;
        string title = "";
        string publisher = "";
        int[] order = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];
        foreach (int slot in order)
        {
            int o = slot * 0x300;
            string t = ReadNullTerminatedUtf8(data, o, 0x200);
            string p = ReadNullTerminatedUtf8(data, o + 0x200, 0x100);
            if (!string.IsNullOrEmpty(t))
            {
                chosenSlot = slot;
                title = t;
                publisher = p;
                break;
            }
        }

        string displayVersion = ReadNullTerminatedUtf8(data, 0x3060, 0x10);
        ulong presenceGroupId = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(0x3038, 8));
        ulong addonBaseId = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(0x3070, 8));
        ulong saveDataOwnerId = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(0x3078, 8));

        return new ControlNacpInspection(
            NupPath: nupPath,
            RawBytes: (ulong)data.Length,
            Sha256: shaHex,
            DisplayVersion: displayVersion,
            Title: title,
            Publisher: publisher,
            LanguageSlot: chosenSlot,
            AddonBaseId: addonBaseId,
            AddonBaseIdHex: $"{addonBaseId:X16}",
            SaveDataOwnerId: saveDataOwnerId,
            SaveDataOwnerIdHex: $"{saveDataOwnerId:X16}",
            PresenceGroupId: presenceGroupId,
            PresenceGroupIdHex: $"{presenceGroupId:X16}",
            AuxiliaryControlPaths: auxControls
        );
    }

    public static bool TryParseNpdmProgramId(byte[] data, out ulong programId, out string? error)
    {
        programId = 0;
        error = null;
        if (data.Length < 0x80)
        {
            error = $"arquivo truncado ({data.Length} B < 128 B)";
            return false;
        }
        if (data[0] != (byte)'M' || data[1] != (byte)'E' || data[2] != (byte)'T' || data[3] != (byte)'A')
        {
            error = "assinatura META ausente";
            return false;
        }

        uint aciOff = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0x70, 4));
        uint aciSz = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0x74, 4));
        if (aciSz < 0x20 || (ulong)aciOff + aciSz > (ulong)data.Length)
        {
            error = $"seção ACI0 fora dos limites (off=0x{aciOff:X}, size={aciSz})";
            return false;
        }
        if (data[aciOff] != (byte)'A' || data[aciOff + 1] != (byte)'C' || data[aciOff + 2] != (byte)'I' || data[aciOff + 3] != (byte)'0')
        {
            error = "assinatura ACI0 ausente";
            return false;
        }

        programId = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(checked((int)aciOff) + 0x10, 8));
        return true;
    }

    public static void ValidateSegmentName(string name, bool isRoot)
    {
        if (isRoot)
        {
            if (name.Length == 0) return;
        }
        else if (string.IsNullOrEmpty(name))
        {
            throw new InvalidDataException("Caminho inseguro no TOC: segmento de nome vazio.");
        }

        if (name == "." || name == "..")
            throw new InvalidDataException($"Caminho inseguro no TOC: segmento relativo '{name}'.");

        if (name.EndsWith(' ') || name.EndsWith('.'))
            throw new InvalidDataException($"Caminho inseguro no TOC (Windows): segmento termina com espaço ou ponto ('{name}').");

        foreach (char c in name)
        {
            if (c < 0x20 || c == '/' || c == '\\' || c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|')
                throw new InvalidDataException($"Caminho inseguro no TOC: caractere proibido em '{name}'.");
        }

        string baseName = name.Split('.')[0];
        if (WindowsReservedNames.Contains(baseName))
            throw new InvalidDataException($"Caminho inseguro no TOC: nome reservado do Windows '{name}'.");
    }

    public static string SafeCombineUnderRoot(string rootDir, string relativePath)
    {
        string fullRoot = Path.GetFullPath(rootDir);
        string[] parts = relativePath.Split(['/', '\\'], StringSplitOptions.None);
        foreach (string part in parts)
            ValidateSegmentName(part, isRoot: false);

        string combined = Path.GetFullPath(Path.Combine([fullRoot, .. parts]));
        string rootWithSep = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;
        if (!combined.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Caminho inseguro escapa do diretório raiz: '{relativePath}'.");

        return combined;
    }

    static bool RangesOverlap(ulong aOff, ulong aLen, ulong bOff, ulong bLen)
    {
        if (aLen == 0 || bLen == 0) return false;
        ulong aEnd = aOff + aLen;
        ulong bEnd = bOff + bLen;
        return aOff < bEnd && bOff < aEnd;
    }

    static string JoinRel(string prefix, string suffix) =>
        string.IsNullOrEmpty(prefix) ? suffix : $"{prefix}/{suffix}";

    static string ReadNullTerminatedUtf8(byte[] data, int off, int maxLen)
    {
        int end = off;
        int limit = Math.Min(data.Length, off + maxLen);
        while (end < limit && data[end] != 0) end++;
        return Encoding.UTF8.GetString(data, off, end - off).Trim();
    }

    static void WriteUInt32Array(Stream s, uint[] arr)
    {
        byte[] buf = new byte[arr.Length * 4];
        for (int i = 0; i < arr.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(i * 4, 4), arr[i]);
        s.Write(buf);
    }

    public static uint RomfsHash(uint parentOffset, ReadOnlySpan<byte> nameBytes)
    {
        uint h = parentOffset ^ 123456789u;
        for (int i = 0; i < nameBytes.Length; i++)
            h = ((h >> 5) | (h << 27)) ^ nameBytes[i];
        return h;
    }

    public static uint RomfsBucketCount(int count)
    {
        if (count < 3) return 3;
        uint cnt = (uint)count;
        if (cnt < 19) return cnt | 1u;
        while (cnt % 2 == 0 || cnt % 3 == 0 || cnt % 5 == 0 || cnt % 7 == 0 ||
               cnt % 11 == 0 || cnt % 13 == 0 || cnt % 17 == 0)
        {
            cnt++;
        }
        return cnt;
    }

    static void ReadExact(Stream s, Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = s.Read(buffer.Slice(total));
            if (n <= 0) throw new EndOfStreamException("Fim de arquivo inesperado ao ler contêiner .nup.");
            total += n;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (dstream != IntPtr.Zero && zstd != null)
        {
            zstd.FreeDStream(dstream);
            dstream = IntPtr.Zero;
        }
        stream.Dispose();
    }

    sealed class RomDirEntry
    {
        public byte[] Name = Array.Empty<byte>();
        public int Parent;
        public uint FirstChild;
        public uint NextSib;
        public uint FirstFile;
        public uint HashNext;
        public uint MetaOff;
    }

    sealed class RomFileEntry
    {
        public byte[] Name = Array.Empty<byte>();
        public int Parent;
        public uint NextSib;
        public int FileIndex;
        public ulong Size;
        public uint HashNext;
        public uint MetaOff;
        public ulong DataRel;
    }

    sealed class HashingWriteStream : Stream
    {
        readonly Stream inner;
        readonly IncrementalHash hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public long BytesWritten { get; private set; }

        public HashingWriteStream(Stream inner) => this.inner = inner;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => BytesWritten;
        public override long Position { get => BytesWritten; set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count)
        {
            inner.Write(buffer, offset, count);
            hasher.AppendData(buffer, offset, count);
            BytesWritten += count;
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            inner.Write(buffer);
            hasher.AppendData(buffer);
            BytesWritten += buffer.Length;
        }

        public string FinalizeSha256Hex() => Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) hasher.Dispose();
            base.Dispose(disposing);
        }
    }
}
