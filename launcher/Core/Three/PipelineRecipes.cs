using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using XC2.Core;

namespace XC3.Core;

/// <summary>
/// For cards whose driver cannot link pipelines quickly (AMD's own on Windows): there a program compiled alone is worth
/// nothing, only the whole pipeline, a vertex and a pixel program with the state they are drawn in. The recipes are that
/// state, from real sessions, with the programs named by their hashes (Data/effect_recipes_?.z). The programs come out of
/// the list made from the person's own game, and both go to the engine's warm list (shader_cache/vk_warm.bin), which it
/// compiles before the game.
/// </summary>
public static class PipelineRecipes
{
    const int Header = 16, Shader = 36, S = 'S', P = 'P';
    readonly record struct Id(ulong Sha, uint Stage, uint A, uint B, uint C, uint D, uint E);

    static ulong Sha(ReadOnlySpan<byte> code) { Span<byte> h = stackalloc byte[20]; SHA1.HashData(code, h); return BinaryPrimitives.ReadUInt64LittleEndian(h); }
    static uint U(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b[at..]);

    /// <summary>Adds what the warm list lacks. Returns how many pipelines went in.</summary>
    public static int Merge(int game, string catalog, string warm)
    {
        using var from = typeof(PipelineRecipes).Assembly.GetManifestResourceStream($"XC2.Core.Data.effect_recipes_{game}.z") ?? throw new InvalidDataException("recipes " + game);
        using var z = new ZLibStream(from, CompressionMode.Decompress);
        using var plain = new MemoryStream();
        z.CopyTo(plain);
        ReadOnlySpan<byte> r = plain.GetBuffer().AsSpan(0, (int)plain.Length);
        if (!r[..4].SequenceEqual("XCR1"u8)) throw new InvalidDataException("recipes");
        int key = (int)U(r, 4), xfb = (int)U(r, 8), programs = (int)U(r, 12), pipes = (int)U(r, 16), at = 20;
        var codes = Programs(File.ReadAllBytes(catalog));

        // what is there already, with the number each record has
        var known = new Dictionary<Id, uint>();
        var drawn = new HashSet<ulong>();
        uint count = 0;
        byte[] old = File.Exists(warm) ? File.ReadAllBytes(warm) : [];
        int end = 0;
        if (old.Length >= Header && old.AsSpan(0, 4).SequenceEqual("SNXW"u8) && U(old, 4) == 1 && U(old, 8) == key && U(old, 12) == xfb)
            for (end = Header; end + 8 <= old.Length;)
            {
                uint type = U(old, end); long size = U(old, end + 4);
                if (end + 8 + size > old.Length) break;
                var body = old.AsSpan(end + 8, (int)size);
                if (type == S && size >= Shader)
                {
                    count++;
                    uint length = U(body, 24);
                    if (U(body, 28) == 0 && U(body, 32) == 0 && length <= size) known.TryAdd(new(Sha(body[(int)(size - length)..]), U(body, 0), U(body, 4), U(body, 8), U(body, 12), U(body, 16), U(body, 20)), count);
                }
                else if (type == P) drawn.Add(Sha(body)); else break;
                end += 8 + (int)size;
            }

        var add = new MemoryStream();
        var word = new byte[4];
        void W(uint v) { BinaryPrimitives.WriteUInt32LittleEndian(word, v); add.Write(word); }
        var number = new uint[programs + 1];
        var ids = new Id[programs + 1];
        for (int i = 1; i <= programs; i++, at += 32)
            ids[i] = new(BinaryPrimitives.ReadUInt64LittleEndian(r[at..]), U(r, at + 8), U(r, at + 12), U(r, at + 16), U(r, at + 20), U(r, at + 24), U(r, at + 28));
        int uses = at, state = at + pipes * 20, made = 0;
        var one = new byte[24 + key]; // 5 numbers, 4 bytes of padding, the state
        for (int i = 0; i < pipes; i++)
        {
            bool all = true;
            for (int k = 0; k < 5; k++) { uint p = U(r, uses + i * 20 + k * 4); all &= p == 0 || known.ContainsKey(ids[p]) || codes.ContainsKey(ids[p].Sha); }
            if (!all) continue;
            for (int k = 0; k < 5; k++)
            {
                uint p = U(r, uses + i * 20 + k * 4);
                if (p != 0 && number[p] == 0 && !known.TryGetValue(ids[p], out number[p]))
                {
                    var (id, code) = (ids[p], codes[ids[p].Sha]);
                    W(S); W((uint)(Shader + code.Length)); W(id.Stage); W(id.A); W(id.B); W(id.C); W(id.D); W(id.E); W((uint)code.Length); W(0); W(0);
                    add.Write(code.Span);
                    known[id] = number[p] = ++count;
                }
                BinaryPrimitives.WriteUInt32LittleEndian(one.AsSpan(k * 4), p == 0 ? 0 : number[p]);
            }
            for (int w = 0; w < key; w += 4) r.Slice(state + w * pipes + i * 4, 4).CopyTo(one.AsSpan(24 + w));
            if (!drawn.Add(Sha(one))) continue;
            W(P); W((uint)one.Length); add.Write(one);
            made++;
        }
        if (made == 0) return 0;
        Directory.CreateDirectory(Path.GetDirectoryName(warm)!);
        string temp = warm + ".part";
        using (var to = File.Create(temp))
        {
            if (end > 0) to.Write(old.AsSpan(0, end));
            else
            {
                var h = new byte[Header];
                "SNXW"u8.CopyTo(h);
                BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(4), 1); BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(8), (uint)key); BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(12), (uint)xfb);
                to.Write(h);
            }
            add.WriteTo(to);
        }
        File.Move(temp, warm, true);
        File.Delete(Path.Combine(Path.GetDirectoryName(warm)!, "vk_precompile.stamp")); // Xenoblade 2's: there is more to do
        LauncherLog.Write($"effects: {made} of {pipes} whole pipelines for {warm}");
        return made;
    }

    // every program of the list, by its hash, cut where the engine cuts it
    static Dictionary<ulong, ReadOnlyMemory<byte>> Programs(byte[] list)
    {
        var all = new Dictionary<ulong, ReadOnlyMemory<byte>>();
        void Add(int at, int length)
        {
            var code = list.AsMemory(at, length);
            if (length < 176) return;
            int real = EffectCatalog.Length(code.Span);
            if (real > 0 && real < length) code = code[..real];
            all.TryAdd(Sha(code.Span), code);
        }
        if (list.AsSpan(0, 4).SequenceEqual("SNXS"u8))
            for (int i = 0, n = (int)U(list, 8), at = 24; i < n; i++) { int length = (int)U(list, at + 12); Add(at + 16, length); at += 16 + length; }
        else
            for (int i = 0, n = (int)U(list, 8), at = 32; i < n; i++) { int length = (int)U(list, at + 4); Add(at + 8, length); at += 8 + (length + 15 & ~15); }
        return all;
    }
}
