using System.Text.RegularExpressions;

namespace XC2.Core;

/// <summary>Roughly how fast a graphics card is, an RTX 5070 being 100. Only picks the first settings a person sees, so a
/// few points either way do not matter. Video memory alone misleads: an RTX 3060 has as much as a 5070 at half its speed.</summary>
public static class GpuTier
{
    // Xenoblade 3 on its busiest square needs about 35 of these points for 1080p at 60 FPS.
    public const int Light = 38, Strong = 60;

    static readonly Dictionary<string, int> Nvidia = Parse(
        "5090:210 5080:140 5070TI:125 5070:100 5060TI:75 5060:63 5050:45 " +
        "4090:175 4080:140 4070TI:112 4070SUPER:105 4070:90 4060TI:68 4060:55 4050:40 " +
        "3090:100 3080:90 3070TI:75 3070:70 3060TI:62 3060:48 3050:33 " +
        "2080TI:70 2080:60 2070SUPER:55 2070:48 2060SUPER:46 2060:40 " +
        "1660:35 1650SUPER:29 1650:22 1630:13 1080TI:55 1080:43 1070TI:39 1070:35 1060:24 1050:13 1030:6 " +
        "980TI:35 980:28 970:24 960:15 950:12");
    static readonly Dictionary<string, int> Amd = Parse(
        "9070XT:120 9070:105 9060XT:75 9060:60 7900:120 7900GRE:100 7800:92 7700:78 7600:55 " +
        "6950:110 6900:105 6800XT:98 6800:85 6750:72 6700XT:68 6700:60 6650:52 6600XT:50 6600:42 6500:20 6400:15 " +
        "5700XT:50 5700:44 5600:40 5500:25 590:28 580:24 570:21 560:12 550:7 480:23 470:20 460:10");
    static readonly Dictionary<string, int> Intel = Parse(
        "B580:62 B570:53 A770:50 A750:46 A580:42 A380:16 A310:11");

    static Dictionary<string, int> Parse(string list) =>
        list.Split(' ').Select(x => x.Split(':')).ToDictionary(x => x[0], x => int.Parse(x[1]));

    /// <summary>null: not a card in the lists.</summary>
    public static int? Score(string name)
    {
        string n = Regex.Replace(name.ToUpperInvariant(), @"\((TM|R)\)", "");
        int? found = null;
        if (Regex.Match(n, @"\b(?:RTX|GTX|GT)\s*(\d{3,4})\s*(TI|SUPER)?") is { Success: true } a) found = Find(Nvidia, a);
        else if (Regex.Match(n, @"\bRX\s*(\d{3,4})\s*(XTX|XT|GRE)?") is { Success: true } b) found = Find(Amd, b);
        else if (Regex.Match(n, @"\bARC\s*([AB]\d{3})()") is { Success: true } c) found = Find(Intel, c);
        else if (Regex.IsMatch(n, @"\bVEGA\s*(56|64)\b")) found = 38;
        else if (Regex.IsMatch(n, @"\b(U?HD|IRIS|RADEON)\b.*\bGRAPHICS\b|\bIRIS\b")) found = 8; // inside the processor
        return found is { } s && Regex.IsMatch(n, @"\b(LAPTOP|MOBILE|MAX-Q)\b|\d{3,4}M\b") ? s * 3 / 4 : found;
    }

    static int? Find(Dictionary<string, int> list, Match m) =>
        list.TryGetValue(m.Groups[1].Value + m.Groups[2].Value, out int exact) ? exact :
        list.TryGetValue(m.Groups[1].Value, out int plain) ? plain : null;

    /// <summary>A card outside the lists goes by its memory, as before.</summary>
    public static bool IsLight(HardwareInfo hw) => Score(hw.GpuName) is { } s ? s < Light : hw.GpuVramGb is > 0 and <= 4.5;
    public static bool IsStrong(HardwareInfo hw) => Score(hw.GpuName) is { } s ? s >= Strong : hw.GpuVramGb >= 11;
}
