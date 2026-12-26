using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace XC2.Core;

public sealed record SlotView(string Slot,string Date,string Stamp,bool HasImage);

// Enumerate only actual XC3 slots. The frontend receives dates, not save contents.
public static class CollectionSlots
{
    static readonly Regex Slot = new(@"^(?:00a|\d\d)$",RegexOptions.CultureInvariant);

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
        string file=Path.Combine(folder,"xenoblade3_data","save","user","bf3game"+id+".tmb");
        var f=new FileInfo(file);
        if (!f.Exists || f.LinkTarget!=null || f.Length!=320*180*3)return null;
        byte[] src=File.ReadAllBytes(file);
        // Pre-v13 captures can be almost all zero except for scattered, invalid pixels.
        if(src.Length!=320*180*3 || src.Count(v=>v!=0)<512)return null;
        return src;
    }

    public static (byte[] Data,string Mime)? Preview(string folder,string id)
    {
        var src=Pixels(folder,id);
        if(src==null)return null;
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