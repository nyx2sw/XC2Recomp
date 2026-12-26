using System.Text.Json.Serialization;

namespace XC2.Core;

/// <summary>A ready picture for Xenoblade 3. Values are the ones of its settings page.</summary>
public sealed record ThreePreset(string Id, string Title, string Say, bool Recommended, string Fps, Dictionary<string, string> Graphics);

public static class ThreePresets
{
    static ThreePreset Make(string id, string title, string say, string fps, string upscale, string resolution, string distance) =>
        new(id, title, say, false, fps, new() { ["upscale"] = upscale, ["resolution"] = resolution, ["scene_distance"] = distance, ["contact_light"] = "natural", ["sun_rays"] = "natural", ["clouds"] = "detailed",
            ["dynamic_resolution"] = "original", ["hidden_scenery"] = "original" }); // what may touch the picture is for the person to turn on

    /// <summary>Four that make sense on this computer, the recommended one first.</summary>
    public static ThreePreset[] For(HardwareInfo hw, bool dlss, bool farther)
    {
        bool rtx = hw.IsNvidiaRtx && dlss, light = GpuTier.IsLight(hw), strong = GpuTier.IsStrong(hw) && hw.GpuVramGb is 0 or >= 7.5;
        bool fast = hw.MonitorRefreshHz >= 100, four = hw.ScreenHeight >= 2160, quad = !four && (hw.ScreenWidth >= 2560 || hw.ScreenHeight >= 1440);
        string native = rtx ? "dlss_native" : "fsr3_native", quality = rtx ? "dlss_quality" : "fsr3_quality", n = rtx ? "DLAA" : "FSR · Nativo", q = rtx ? "DLSS" : "FSR · Qualidade";
        string f = fast ? "120" : "60", far = strong && farther ? "long" : "original";
        var all = new Dictionary<string, ThreePreset>
        {
            ["4k"] = Make("4k", $"4K {q} · 60 FPS", "A imagem mais nítida em telas 4K.", "60", quality, "2.5", far),
            ["1440n"] = Make("1440n", $"1440p {n} · {f} FPS", "Nítida e fluida. Para placas fortes.", f, native, "2.5", far),
            ["1440q"] = Make("1440q", $"1440p {q} · {f} FPS", "Quase a mesma imagem, com mais folga.", f, quality, "1.6667", far),
            ["1080n"] = Make("1080n", $"1080p {n} · 60 FPS", "Boa imagem com qualquer placa recente.", "60", native, "1.875", "original"),
            ["1080q"] = Make("1080q", $"1080p {q} · 60 FPS", "A mais leve. O jogo desenha em 720p e aumenta.", "60", quality, "1.25", "original"),
            // the console's own picture and pace, without what was added to the light
            ["original"] = new("original", "Original", "A mesma imagem e o mesmo ritmo do console.", false, "game", new()
                { ["upscale"] = native, ["resolution"] = "1.875", ["scene_distance"] = "original", ["contact_light"] = "original", ["sun_rays"] = "original", ["clouds"] = "original", ["dynamic_resolution"] = "original", ["hidden_scenery"] = "original" })
        };
        string best = light ? "1080q" : four && strong ? "4k" : quad && strong ? "1440n" : quad ? "1440q" : "1080n";
        string[] rest = light ? ["1080n"] : best is "4k" ? ["1440n", "1440q"] : best is "1440n" ? ["1440q", "4k"] : best is "1440q" ? ["1440n", "1080n"] : ["1440q", "1080q"];
        return [all[best] with { Recommended = true }, .. rest.Select(k => all[k]), all["original"]];
    }
}
