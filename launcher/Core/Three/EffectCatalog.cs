using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using XC2.Core;

namespace XC3.Core;

/// <summary>
/// Every graphics program of Xenoblade 1 or 3, taken from the person's own copy of the game and written to
/// shader_cache/xc?_catalog.bin, for the engine to compile before the first game instead of in the middle of one.
/// The archives are read from end to end, whatever their indexes say: a program is known by its header and by where it
/// ends, as the engine itself decides it. Nothing of the game comes with the launcher: only which vertex programs are
/// drawn with which geometry ones, by their hashes (Data/effect_pairs.tsv).
/// </summary>
public static class EffectCatalog
{
    public const string One = "xc1_catalog.bin", Three = "xc3_catalog.bin";
    const int Header = 128, Smallest = 160, Longest = 0x100000, Piece = 32 << 20, Tail = 1 << 20, Block = 1 << 29;

    const byte ListVersion = 1; // in a byte the engine does not read: a list made before it is made again. 1: programs at any 8 bytes

    readonly record struct Key(ulong A, ulong B, uint C);
    sealed class Found { public byte Stage; public required byte[] Code; public int Times; public Key Id; }

    public static string FileIn(string game, bool one) => Path.Combine(game, "shader_cache", one ? One : Three);

    /// <summary>Whether the file is there and whole. It ends exactly where its own numbers say.</summary>
    public static bool Ready(string game, bool one)
    {
        try
        {
            using var f = File.OpenRead(FileIn(game, one));
            Span<byte> h = stackalloc byte[32];
            return f.Length > 32 && f.ReadAtLeast(h, 32, false) == 32 && h[..4].SequenceEqual("XC3C"u8) && h[4] == 1 && h[24] >= ListVersion && BinaryPrimitives.ReadUInt32LittleEndian(h[8..]) > 1000;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>say: from 0 to 100. Takes a minute or two on an SSD: it reads the whole game.</summary>
    public static (int Programs, int Pairs) Build(string archive, string output, ZstdNative? zstd, Action<double>? say, CancellationToken ct, int workers = 0)
    {
        var clock = Stopwatch.StartNew();
        using var file = File.OpenHandle(archive, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long size = RandomAccess.GetLength(file), done = 0;
        var all = new ConcurrentDictionary<Key, Found>();
        if (workers <= 0) workers = Math.Clamp(Environment.ProcessorCount / 3, 1, 6);
        int blocks = 0, refused = 0;
        Parallel.For(0L, (size + Piece - 1) / Piece, new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = ct }, () => new Worker(zstd), (i, _, w) =>
        {
            long at = i * Piece;
            int own = (int)Math.Min(Piece, size - at), have = (int)Math.Min(own + (long)Tail, size - at);
            var buffer = w.Room(ref w.Raw, have);
            for (int got = 0; got < have;)
            {
                int n = RandomAccess.Read(file, buffer.AsSpan(got, have - got), at + got);
                if (n <= 0) throw new EndOfStreamException();
                got += n;
            }
            var raw = buffer.AsSpan(0, have);
            Scan(raw, own, all);
            Span<byte> h = stackalloc byte[16];
            for (int p = 0; p < own;)
            {
                int q = raw[p..Math.Min(own + 3, have)].IndexOf("xbc1"u8);
                if (q < 0) break;
                p += q;
                int step = 4;
                if (p + 48 <= have || at + p + 48 <= size)
                {
                    if (p + 16 <= have) raw.Slice(p, 16).CopyTo(h); else RandomAccess.Read(file, h, at + p);
                    uint kind = BinaryPrimitives.ReadUInt32LittleEndian(h[4..]), open = BinaryPrimitives.ReadUInt32LittleEndian(h[8..]), shut = BinaryPrimitives.ReadUInt32LittleEndian(h[12..]);
                    if (kind is 1 or 3 && open < Block && shut is > 0 and < Block && at + p + 48 + shut <= size)
                    {
                        byte[] packed;
                        if (p + 48 + (long)shut <= have) raw.Slice(p + 48, (int)shut).CopyTo(packed = new byte[shut]);
                        else
                        {
                            packed = new byte[shut];
                            for (int got = 0; got < packed.Length;)
                            {
                                int n = RandomAccess.Read(file, packed.AsSpan(got), at + p + 48 + got);
                                if (n <= 0) throw new EndOfStreamException();
                                got += n;
                            }
                        }
                        int length = w.Open(kind, packed, (int)open);
                        if (length >= 0)
                        {
                            var plain = w.Plain.AsSpan(0, length);
                            Scan(plain, length, all);
                            Inner(w, plain, all);
                            Interlocked.Increment(ref blocks);
                            step = 48 + (int)shut;
                        }
                        else Interlocked.Increment(ref refused);
                    }
                }
                p += step;
            }
            say?.Invoke(95.0 * Interlocked.Add(ref done, own) / size);
            return w;
        }, _ => { });
        ct.ThrowIfCancellationRequested();

        // the ones used by most of the game first
        var list = all.Values.OrderByDescending(f => f.Times).ThenBy(f => f.Stage).ThenBy(f => f.Id.A).ThenBy(f => f.Id.B).ToList();
        if (list.Count < 1000) throw new InvalidDataException($"effects: only {list.Count} programs in {archive}");
        var where = new Dictionary<Key, int>();
        for (int i = 0; i < list.Count; i++) where[list[i].Id] = i;
        var pairs = Pairs().Where(p => where.ContainsKey(p.Vertex) && where.ContainsKey(p.Geometry)).Select(p => (V: where[p.Vertex], G: where[p.Geometry], p.Mask)).ToList();

        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        string temp = output + ".part";
        try
        {
            using (var to = new BufferedStream(File.Create(temp), 1 << 20))
            {
                var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var head = new byte[32];
                to.Write(head);
                void Put(ReadOnlySpan<byte> b) { to.Write(b); hash.AppendData(b); }
                Span<byte> few = stackalloc byte[16];
                foreach (var f in list)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(few, f.Stage);
                    BinaryPrimitives.WriteUInt32LittleEndian(few[4..], (uint)f.Code.Length);
                    Put(few[..8]);
                    Put(f.Code);
                    few.Clear();
                    Put(few[..(-f.Code.Length & 15)]);
                }
                foreach (var (v, g, mask) in pairs)
                {
                    BinaryPrimitives.WriteInt32LittleEndian(few, v);
                    BinaryPrimitives.WriteInt32LittleEndian(few[4..], g);
                    BinaryPrimitives.WriteUInt32LittleEndian(few[8..], mask);
                    Put(few[..12]);
                }
                "XC3C"u8.CopyTo(head);
                head[4] = 1;
                head[24] = ListVersion;
                BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(8), list.Count);
                BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(12), pairs.Count);
                hash.GetHashAndReset().AsSpan(0, 8).CopyTo(head.AsSpan(16));
                to.Flush();
                to.Position = 0;
                to.Write(head);
            }
            File.Move(temp, output, true);
        }
        finally { try { File.Delete(temp); } catch (IOException) { } }
        say?.Invoke(100);
        LauncherLog.Write($"effects: {list.Count} programs and {pairs.Count} pairs from {blocks} blocks ({refused} refused) in {clock.Elapsed.TotalSeconds:0} s, {workers} threads");
        return (list.Count, pairs.Count);
    }

    static List<(Key Vertex, Key Geometry, uint Mask)> Pairs()
    {
        var made = new List<(Key, Key, uint)>();
        using var s = typeof(EffectCatalog).Assembly.GetManifestResourceStream("XC2.Core.Data.effect_pairs.tsv");
        if (s == null) return made;
        using var r = new StreamReader(s);
        static Key Read(string hex) { var b = Convert.FromHexString(hex); return Of(b); }
        while (r.ReadLine() is { } line)
            if (line.Split('\t') is [var v, var g, var m]) made.Add((Read(v), Read(g), uint.Parse(m)));
        return made;
    }

    static Key Of(ReadOnlySpan<byte> sha1) => new(BinaryPrimitives.ReadUInt64BigEndian(sha1), BinaryPrimitives.ReadUInt64BigEndian(sha1[8..]), BinaryPrimitives.ReadUInt32BigEndian(sha1[16..]));

    sealed class Worker(ZstdNative? zstd)
    {
        public byte[] Raw = [], Plain = [], Deep = [];
        public byte[] Room(ref byte[] b, int size) => b.Length >= size ? b : b = new byte[size];
        /// <summary>Opens a block into Plain; its length, or -1.</summary>
        public int Open(uint kind, byte[] packed, int open)
        {
            if (kind == 3)
            {
                if (zstd == null || open <= 0) return -1;
                Room(ref Plain, open);
                nuint n = zstd.Decompress(Plain, packed);
                return zstd.IsError(n) ? -1 : (int)n;
            }
            return Inflate(ref Plain, packed, Math.Max(open, 1), out _);
        }
        /// <summary>A zlib stream into a buffer, which grows to a limit; used: how much of the input it took.</summary>
        public int Inflate(ref byte[] into, byte[] packed, int expected, out long used, int limit = Block)
        {
            used = 0;
            using var from = new MemoryStream(packed, false);
            try
            {
                using var z = new ZLibStream(from, CompressionMode.Decompress);
                Room(ref into, expected);
                int n = 0;
                for (;;)
                {
                    if (n == into.Length)
                    {
                        if (n >= limit) break;
                        Array.Resize(ref into, Math.Min(limit, Math.Max(1 << 16, n * 2)));
                    }
                    int k = z.Read(into, n, into.Length - n);
                    if (k <= 0) break;
                    n += k;
                }
                used = from.Position;
                return n;
            }
            catch (InvalidDataException) { return -1; }
        }
    }

    // Effect packages keep their programs in zlib streams of their own
    static void Inner(Worker w, ReadOnlySpan<byte> d, ConcurrentDictionary<Key, Found> all)
    {
        var top = d[..Math.Min(d.Length, 4096)];
        if (top.IndexOf("efxa"u8) < 0 && top.IndexOf("Firehawk"u8) < 0 && !(d.Length > 5 && d.Slice(1, 4).SequenceEqual("BMAR"u8))) return;
        ReadOnlySpan<byte> mark = [0x78, 0x9c];
        for (int i = 0; i < d.Length;)
        {
            int q = d[i..].IndexOf(mark);
            if (q < 0) return;
            i += q;
            var packed = d.Slice(i, Math.Min(1 << 22, d.Length - i)).ToArray();
            int n = w.Inflate(ref w.Deep, packed, 1 << 20, out _, 1 << 24);
            if (n >= Smallest) Scan(w.Deep.AsSpan(0, n), n, all, 4);
            i += 2; // where a stream ends is not told exactly, and a false start costs nothing
        }
    }

    // A block of bytes for whole programs, each kept once. own: the ones that begin after it are for the next piece
    // by: how they are aligned. The effect packages keep them at 8 bytes, not 16: until 0.7.1 the 73 geometry programs of
    // 3's battle effects were passed over for it, and each stopped the game for one to three seconds
    static void Scan(ReadOnlySpan<byte> b, int own, ConcurrentDictionary<Key, Found> all, int by = 8)
    {
        Span<byte> sha = stackalloc byte[20];
        for (int o = 0; o < own && o + 176 <= b.Length; o += by)
        {
            byte x = b[o];
            if (x != 0x81 && x != 0x82) continue;
            uint w = BinaryPrimitives.ReadUInt32LittleEndian(b[o..]);
            uint type = w & 31, stage = (w >> 10) & 15, high = w >> 16;
            if (((w >> 5) & 31) != 4 || stage is < 1 or > 5 || (type == 2) != (stage == 5)) continue;
            if (stage == 4 ? (high & 0xf) != 0xc : (high & ~0x201u) != 0xc) continue;
            if (((b[o + 129] & 15) >> 1) == 0 || BinaryPrimitives.ReadUInt64LittleEndian(b[(o + 136)..]) == 0) continue;
            int length = Length(b[o..]);
            if (length < Smallest) continue;
            var code = b.Slice(o, length);
            SHA1.HashData(code, sha);
            var id = Of(sha);
            if (all.TryGetValue(id, out var had)) Interlocked.Increment(ref had.Times);
            else if (Sound(code)) Interlocked.Increment(ref all.GetOrAdd(id, new Found { Stage = (byte)(stage - 1), Code = code.ToArray(), Id = id }).Times);
            o += (length & ~15) - by;
        }
    }

    // Bytes that only look like a program have instructions the real ones never use
    static readonly bool[] Known = ReadKnown();
    static bool[] ReadKnown()
    {
        var known = new bool[4096];
        using var s = typeof(EffectCatalog).Assembly.GetManifestResourceStream("XC2.Core.Data.effect_ops.txt")!;
        using var r = new StreamReader(s);
        foreach (var op in r.ReadToEnd().Split(' ')) known[Convert.ToInt32(op, 16)] = true;
        return known;
    }
    static bool Sound(ReadOnlySpan<byte> code)
    {
        Span<int> strange = stackalloc int[4];
        int n = 0;
        for (int i = Header; i + 16 <= code.Length; i += 16)
        {
            int op = BinaryPrimitives.ReadUInt16LittleEndian(code[i..]) & 0xfff;
            if (op <= 1) return false;
            if (Known[op] || strange[..n].Contains(op)) continue;
            if (n == 3) return false;
            strange[n++] = op;
        }
        return true;
    }

    // From the header to the end, 0 when it is not a whole program: the engine's own rule (ampere_shader_hash)
    internal static int Length(ReadOnlySpan<byte> b)
    {
        int n = Math.Min((b.Length - Header) / 16, (Longest - Header) / 16), far = 0;
        if (n > 16384) n = 16384;
        bool table = false;
        var body = MemoryMarshal.Cast<byte, ulong>(b.Slice(Header, n * 16));
        for (int i = 0; i < n; i++)
        {
            ulong a = body[i * 2], c = body[i * 2 + 1];
            if (a == 0 && c == 0) return 0;
            uint op = (uint)(a & 0xfff);
            if (((c >> 41) & 0x1f) == 0 && op != 0x918 && i < 2) return 0;
            if (op is not (0x947 or 0x547 or 0x944 or 0x945 or 0x949 or 0x94d)) continue;
            bool always = ((a >> 12) & 15) == 7 && ((c >> 23) & 15) == 7;
            ulong raw = ((a >> 32) & ~3ul) | ((c & 0x3fffful) << 32);
            long jump = (raw & (1ul << 49)) != 0 ? (long)(raw | ~((1ul << 50) - 1)) : (long)raw, t = (long)(i + 1) * 16 + jump;
            uint to = t < 0 ? 0 : (uint)(t >> 4);
            if (op == 0x949) table = true;
            else if (op != 0x94d && to > far && to < n) far = (int)to;
            if (!table && op == 0x94d && always && i >= far) return Header + (i + 1) * 16;
            if (op == 0x947 && always && i >= far && (to == i || !table && to <= i)) return Header + (i + 1) * 16;
        }
        return 0;
    }
}
