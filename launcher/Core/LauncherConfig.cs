using System.Text.Json;
using System.Text.Json.Serialization;

namespace XC2.Core;

public sealed class LauncherConfig
{
    public string? InstallPath { get; set; }
    public string Preset { get; set; } = "120_1440_dlaa";
    public string Language { get; set; } = "auto"; // auto (the one of Windows) | pt | en | es | fr | de | it | ja
    public bool PresetChosen { get; set; } = false;   // by the person; until then the first guide opens on what suits the computer
    public string AccentTheme { get; set; } = "aegis"; // aegis | pyra | mythra | torna
    public string SoundLevel { get; set; } = "low";    // off | low | med | high
    public bool MusicEnabled { get; set; } = true;
    public string MusicTrack { get; set; } = "m01";    // m01 | m90 | m02 | m103
    public string MusicTrackThree { get; set; } = "title"; // title | future | yzana | maktha
    public string MusicTrackOne { get; set; } = "theme"; // theme | colony9 | gaur | shoulder
    public string? SetupThreeFile { get; set; }        // an installation of Xenoblade 3 not finished yet, to go on with
    public string? SetupThreeTarget { get; set; }
    public int CustomXc2Fps { get; set; } = 120;       // 60 | 90 | 120 | 144 | 165 | 240
    public string Xc2Distance { get; set; } = "auto"; // auto (long on a strong card) | original | long | max: grass, plants and scenery of Xenoblade 2
    public static readonly string[] Xc2Distances = ["auto", "original", "long", "max"];
    public bool MinimizeOnLaunch { get; set; } = false;
    public bool CloseAfterLaunch { get; set; } = false;
    public bool AutoCheckUpdates { get; set; } = true;
    public bool OnboardingCompleted { get; set; } = false;
    public int OnboardingVersion { get; set; } = 0;

    static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static LauncherConfig Load(string? path = null)
    {
        var file = path ?? LauncherPaths.ConfigFile;
        try
        {
            if (File.Exists(file))
            {
                var cfg = JsonSerializer.Deserialize<LauncherConfig>(File.ReadAllText(file), JsonOpts);
                if (cfg != null) return cfg;
            }
        }
        catch (Exception ex) { LauncherLog.Write("config load: " + ex.Message); }
        return new LauncherConfig();
    }

    public void Save(string? path = null)
    {
        var file = path ?? LauncherPaths.ConfigFile;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + $".tmp.{Environment.ProcessId}";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOpts));
        File.Move(tmp, file, overwrite: true);
    }
}

public sealed record LaunchPreset(
    string Id,
    string Name,
    string ShortTag,
    string Description,
    string ResolutionScale,
    string Upscale,
    int TargetFps,
    bool Selective4kScale,
    string Badge
);

public static class LaunchPresets
{
    public static readonly LaunchPreset[] All =
    [
        new("120_4k_dlss_qual", "4K DLSS · 120 FPS", "1440p → 4K · 120 FPS",
            "A imagem mais nítida em telas 4K.",
            "2.5", "dlss_quality", 120, false, "Máxima Nitidez"),
        new("120_1440_dlaa", "1440p DLAA · 120 FPS", "1440p · 120 FPS",
            "Nítida e fluida. Para placas fortes.",
            "2.5", "dlss_native", 120, false, "Recomendado"),
        new("120_1440_dlss_qual", "1440p DLSS · 120 FPS", "960p → 1440p · 120 FPS",
            "Quase a mesma imagem, com mais folga.",
            "1.6667", "dlss_quality", 120, false, "1440p Fluido"),
        new("60_1440_dlss_qual", "1440p DLSS · 60 FPS", "960p → 1440p · 60 FPS",
            "Leve e silencioso em telas 1440p.",
            "1.6667", "dlss_quality", 60, false, "Leve 1440p"),
        new("60_1440_dlaa", "1440p DLAA · 60 FPS", "1440p · 60 FPS",
            "Nítida, com FPS constante.",
            "2.5", "dlss_native", 60, false, "Estável"),
        new("60_4k_dlaa", "4K DLAA · 60 FPS", "4K · 60 FPS",
            "O máximo de detalhe. Pede uma placa muito forte.",
            "3.75", "dlss_native", 60, false, "Ultra 4K"),
        new("120_1080_dlaa", "1080p DLAA · 120 FPS", "1080p · 120 FPS",
            "Fluida em telas 1080p.",
            "1.875", "dlss_native", 120, false, "Desempenho"),
        new("60_1080_dlaa", "1080p DLAA · 60 FPS", "1080p · 60 FPS",
            "Para placas intermediárias.",
            "1.875", "dlss_native", 60, false, "Leve"),
        new("60_1080_qual", "1080p DLSS · 60 FPS", "720p → 1080p · 60 FPS",
            "Para placas simples ou antigas.",
            "1.25", "dlss_quality", 60, false, "Placas simples"),
        new("original", "Original", "Original · Switch 2",
            "A mesma imagem e o mesmo ritmo do console.",
            "1", "auto", 60, false, "Switch 2"),
        new("custom", "Personalizado", "Personalizado",
            "Os seus ajustes.",
            "", "", 0, false, "Manual")
    ];

    public static LaunchPreset Find(string id) =>
        All.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? All[0];
}
