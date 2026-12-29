using System.Buffers.Binary;
using System.Text;

namespace XC2.Core;

/// <summary>A piece of music and how the game repeats it. Tail: what is left after LoopEnd sounds over the new beginning.
/// Gain: brings it to the loudness of the music of Xenoblade 2 (about -22 LUFS).</summary>
public sealed record MusicTrack(string Id, string Title, string Where, double LoopEndSec, bool Tail, double Gain, double LoopStartSec = 0);

/// <summary>
/// The music of Xenoblade 3, read from the player's own copy like the one of Xenoblade 2. It sits in a Wwise package inside the
/// data of the game (romfs image -> sound/bgm*.pck -> one stream per piece), already in Opus: it is wrapped, never encoded again.
/// Which stream is which comes from the game's own tree of music: menu/title, menu/title_dlc4 and the fields f011 and f081.
/// Xenoblade 1 keeps its music the same way, in one package; its streams are the ones the game reads on each screen.
/// </summary>
public sealed class GameAudioThree(string cacheDir, bool one = false)
{
    static readonly (MusicTrack Track, string Package, uint Stream)[] CatalogOne =
    [
        (new("theme", "Main Theme", "Tela de título", 0, false, .376), "BGM.pck", 736092253),
        (new("colony9", "Colony 9", "Colônia 9", 185.989563, false, .412, 35.286938), "BGM.pck", 158304593),
        (new("gaur", "Gaur Plains", "Planície de Gaur", 248.985542, false, .184, 21.615271), "BGM.pck", 1040189021),
        (new("shoulder", "Bionis' Shoulder", "Futuro Conectado", 172.270646, false, .55, 16.272000), "BGM.pck", 106152103),
    ];
    (MusicTrack Track, string Package, uint Stream)[] Pieces => one ? CatalogOne : Catalog;
    static readonly (MusicTrack Track, string Package, uint Stream)[] Catalog =
    [
        (new("title", "Off-Seer", "Tela de título", 198.0, true, .82), "bgm.pck", 120609928),
        (new("future", "At Our Life's End", "Futuro Redimido", 231.623303, true, 1.1), "bgm_dlc4.pck", 302741318),
        (new("yzana", "Yzana Plains", "Exploração", 0, false, .57), "bgm.pck", 1038549319),
        (new("maktha", "Maktha Wildwood", "Exploração", 0, false, .72), "bgm.pck", 1070611621),
    ];

    readonly object gate = new();
    string known = "";
    MusicTrack[] tracks = [];

    string Image(string folder) => one ? Path.Combine(folder, "xenoblade1_data", "addons", "0100ff500e34b001.romfs") : Path.Combine(folder, "xenoblade3_data", "addons", "010074f013263009.romfs");

    /// <summary>What this copy of the game can play. The package is only looked into once per folder.</summary>
    public MusicTrack[] List(string folder)
    {
        lock (gate)
        {
            if (folder == known) return tracks;
            known = folder; tracks = [];
            if (folder.Length == 0 || !File.Exists(Image(folder))) return tracks;
            try
            {
                using var f = Open(folder);
                var found = Find(f, Pieces.Select(c => (c.Package, c.Stream)).ToArray());
                tracks = Pieces.Where(c => found.ContainsKey(c.Stream)).Select(c => c.Track).ToArray();
            }
            catch (Exception ex) { LauncherLog.Write($"music of {(one ? 1 : 3)}: " + ex.Message); }
            return tracks;
        }
    }

    public (byte[] Data, string Mime)? GetOgg(string folder, string id)
    {
        var entry = Pieces.FirstOrDefault(c => c.Track.Id == id);
        if (entry.Track == null || folder.Length == 0) return null;
        var cached = Path.Combine(cacheDir, $"bgm{(one ? 1 : 3)}_{id}_v1.ogg");
        lock (gate)
        {
            if (!File.Exists(cached) || new FileInfo(cached).Length < 1024)
            {
                if (!File.Exists(Image(folder))) return null;
                using var f = Open(folder);
                if (!Find(f, [(entry.Package, entry.Stream)]).TryGetValue(entry.Stream, out var at)) return null;
                var ogg = WemToOgg(Read(f, at.Offset, at.Size));
                Directory.CreateDirectory(cacheDir);
                var temp = cached + $".tmp.{Environment.ProcessId}";
                File.WriteAllBytes(temp, ogg);
                File.Move(temp, cached, true);
                LauncherLog.Write($"audio: cached {entry.Track.Title} ({ogg.Length / 1024:N0} KiB)");
            }
        }
        return (File.ReadAllBytes(cached), "audio/ogg");
    }

    FileStream Open(string folder) => new(Image(folder), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
    static uint U32(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b[at..]);

    static byte[] Read(FileStream f, long offset, long size)
    {
        if (offset < 0 || size is < 0 or > 64 << 20 || offset + size > f.Length) throw new InvalidDataException("Outside the image.");
        var b = new byte[size];
        f.Position = offset;
        f.ReadExactly(b);
        return b;
    }

    static Dictionary<uint, (long Offset, long Size)> Find(FileStream f, (string Package, uint Stream)[] wanted)
    {
        var result = new Dictionary<uint, (long, long)>();
        foreach (var group in wanted.GroupBy(w => w.Package))
        {
            if (!Files(f).TryGetValue("sound/" + group.Key, out var file)) continue;
            var head = Read(f, file.Offset, 8);
            if (!head.AsSpan(0, 4).SequenceEqual("AKPK"u8)) continue;
            var h = Read(f, file.Offset, 8 + (long)U32(head, 4));
            // names of languages, then the banks, then the streams: number, unit, size, place, language
            int at = 28 + (int)U32(h, 12) + (int)U32(h, 16), count = (int)U32(h, at);
            for (int i = 0, p = at + 4; i < count; i++, p += 20)
            {
                uint id = U32(h, p);
                if (group.Any(w => w.Stream == id)) result[id] = (file.Offset + (long)U32(h, p + 12) * U32(h, p + 4), U32(h, p + 8));
            }
        }
        return result;
    }

    /// <summary>The files in the folder "sound" of a romfs image.</summary>
    static Dictionary<string, (long Offset, long Size)> Files(FileStream f)
    {
        var h = Read(f, 0, 80);
        long Q(int i) => BinaryPrimitives.ReadInt64LittleEndian(h.AsSpan(i * 8));
        if (Q(0) != 80) throw new InvalidDataException("Not a romfs image.");
        byte[] dirs = Read(f, Q(3), Q(4)), files = Read(f, Q(7), Q(8));
        uint sound = uint.MaxValue;
        for (int p = 0; p + 24 <= dirs.Length;)
        {
            int n = (int)U32(dirs, p + 20);
            if (U32(dirs, p) == 0 && Encoding.UTF8.GetString(dirs, p + 24, n) == "sound") sound = (uint)p;
            p += 24 + (n + 3 & ~3);
        }
        var r = new Dictionary<string, (long, long)>();
        for (int p = 0; p + 32 <= files.Length;)
        {
            int n = (int)U32(files, p + 28);
            if (U32(files, p) == sound)
                r["sound/" + Encoding.UTF8.GetString(files, p + 32, n)] = (Q(9) + BinaryPrimitives.ReadInt64LittleEndian(files.AsSpan(p + 8)), BinaryPrimitives.ReadInt64LittleEndian(files.AsSpan(p + 16)));
            p += 32 + (n + 3 & ~3);
        }
        return r;
    }

    /// <summary>Wwise Opus: packets one after the other, their sizes in the table "seek".</summary>
    public static byte[] WemToOgg(byte[] wem)
    {
        if (wem.Length < 64 || !wem.AsSpan(0, 4).SequenceEqual("RIFF"u8)) throw new InvalidDataException("Not a Wwise stream.");
        int fmt = -1, seek = -1, seekSize = 0, data = -1;
        for (int p = 12; p + 8 <= wem.Length;)
        {
            int size = (int)U32(wem, p + 4), body = p + 8;
            var tag = wem.AsSpan(p, 4);
            if (tag.SequenceEqual("fmt "u8)) fmt = body;
            else if (tag.SequenceEqual("seek"u8)) (seek, seekSize) = (body, size);
            else if (tag.SequenceEqual("data"u8)) { data = body; break; }
            p = body + size + (size & 1);
        }
        if (fmt < 0 || seek < 0 || data < 0 || BinaryPrimitives.ReadUInt16LittleEndian(wem.AsSpan(fmt)) != 0x3041) throw new InvalidDataException("Not Wwise Opus.");
        var packets = new List<ArraySegment<byte>>(seekSize / 2);
        int at = data;
        for (int p = seek; p + 2 <= seek + seekSize; p += 2)
        {
            int size = BinaryPrimitives.ReadUInt16LittleEndian(wem.AsSpan(p));
            if (size == 0 || at + size > wem.Length) throw new InvalidDataException("Broken Wwise stream.");
            packets.Add(new ArraySegment<byte>(wem, at, size));
            at += size;
        }
        return GameAudio.OpusToOgg(packets, wem[fmt + 2], U32(wem, fmt + 4), BinaryPrimitives.ReadUInt16LittleEndian(wem.AsSpan(fmt + 32)), U32(wem, fmt + 24));
    }
}
