using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace XC2.Core;

public sealed record SlotView(string Slot,string Date,string Stamp,bool HasImage);

// Enumerate only actual XC3 slots. The frontend receives dates, not save contents.
public static class CollectionSlots
{
    static readonly Regex Slot = new(@"^(?:00a|\d\d)$",RegexOptions.CultureInvariant);

    // Xenoblade 1 keeps its files as the third does, with the same 320x180 picture: bfsgame of the campaign, bfsmeria of
    // Future Connected. Here a slot of the second carries an m before it.
    static readonly Regex OneSlot = new(@"^m?(?:00a|\d\d)$",RegexOptions.CultureInvariant);
    static string OneFile(string id) => id[0]=='m' ? "bfsmeria"+id[1..] : "bfsgame"+id;
    public static SlotView[] ScanOne(string folder)
    {
        if (string.IsNullOrEmpty(folder)) return [];
        string root=Path.Combine(folder,"xenoblade1_data","save","user");
        try
        {
            if(!Directory.Exists(root))return [];
            return new DirectoryInfo(root).EnumerateFiles("bfs*.sav")
                .Select(p=>(File:p,Id:p.Name.StartsWith("bfsmeria",StringComparison.Ordinal) ? "m"+p.Name[8..^4] : p.Name.StartsWith("bfsgame",StringComparison.Ordinal) ? p.Name[7..^4] : ""))
                .Where(p=>p.File.Length>0 && OneSlot.IsMatch(p.Id)).OrderByDescending(p=>p.File.LastWriteTimeUtc)
                .Select(p=>new SlotView(p.Id,p.File.LastWriteTime.ToString(Lang.DateTime, Lang.Culture),p.File.LastWriteTimeUtc.Ticks.ToString(),PixelsOne(folder,p.Id)!=null)).ToArray();
        }
        catch(IOException){return [];}
        catch(UnauthorizedAccessException){return [];}
    }
    static byte[]? PixelsOne(string folder,string id) => string.IsNullOrEmpty(folder)||!OneSlot.IsMatch(id) ? null :
        Picture(Path.Combine(folder,"xenoblade1_data","save","user",OneFile(id)+".tmb"));
    public static (byte[] Data,string Mime)? PreviewOne(string folder,string id) => PixelsOne(folder,id) is {} src ? Bitmap(src) : null;

    public static SlotView[] Scan(string folder)
    {
        if (string.IsNullOrEmpty(folder)) return [];
        string root=Path.Combine(folder,"xenoblade3_data","save","user");
        try
        {
            if(!Directory.Exists(root))return [];
            return new DirectoryInfo(root).EnumerateFiles("bf3game*.sav")
                .Where(p=>p.Length>0 && Slot.IsMatch(p.Name[7..^4]))
                .OrderByDescending(p=>p.LastWriteTimeUtc)
                .Select(p=>new SlotView(p.Name[7..^4],p.LastWriteTime.ToString(Lang.DateTime, Lang.Culture),
                    p.LastWriteTimeUtc.Ticks.ToString(),Pixels(folder,p.Name[7..^4])!=null)).ToArray();
        }
        catch(IOException){return [];}
        catch(UnauthorizedAccessException){return [];}
    }

    static byte[]? Pixels(string folder,string id)
    {
        if(string.IsNullOrEmpty(folder)||!Slot.IsMatch(id))return null;
        return Picture(Path.Combine(folder,"xenoblade3_data","save","user","bf3game"+id+".tmb"));
    }
    static byte[]? Picture(string file)
    {
        var f=new FileInfo(file);
        if (!f.Exists || f.LinkTarget!=null || f.Length!=320*180*3)return null;
        byte[] src=File.ReadAllBytes(file);
        // Pre-v13 captures can be almost all zero except for scattered, invalid pixels.
        if(src.Length!=320*180*3 || src.Count(v=>v!=0)<512)return null;
        return src;
    }

    public static (byte[] Data,string Mime)? Preview(string folder,string id)
    {
        return Pixels(folder,id) is {} src ? Bitmap(src) : null;
    }
    static (byte[] Data,string Mime) Bitmap(byte[] src)
    {
        // 320 RGB pixels per row, already DWORD-aligned. Negative height keeps row order.
        byte[] bmp=new byte[src.Length+54];
        void field(int offset,int value)=>BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(offset),value);
        bmp[0]=(byte)'B';bmp[1]=(byte)'M';field(2,bmp.Length);field(10,54);field(14,40);
        field(18,320);field(22,-180);bmp[26]=1;bmp[28]=24;field(34,src.Length);
        for(int i=0;i<src.Length;i+=3)
        {
            bmp[i+54]=src[i+2];bmp[i+55]=src[i+1];bmp[i+56]=src[i];
        }
        return (bmp,"image/bmp");
    }
}