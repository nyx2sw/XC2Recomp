namespace XC2.Core;

// Explicit launch settings override the INI, including legacy 0.3.x profiles.
// Display and apply exactly the values we pass to XC3.
public sealed record RenderSize(string Scale,int Width,int Height,bool Standard);
public sealed record GraphicsOptions(Dictionary<string,string[]> Choices, Dictionary<string,string> Mae,
    Dictionary<string,RenderSize[]> Resolutions);

public static class CollectionGraphics
{
    internal static readonly Dictionary<string,string> Defaults = new()
    {
        ["resolution"]="1.6667", ["upscale"]="dlss_quality", ["dlss_preset"]="m",
        ["tonemap"]="native", ["bloom_mode"]="native", ["scene_distance"]="original", ["contact_light"]="natural", ["sun_rays"]="natural", ["clouds"]="detailed", ["hidden_scenery"]="plants", ["dynamic_resolution"]="auto",
        ["discord_presence"]="0"
    };

    // Set once from the graphics card. A simple one starts at 1080p from 720p. At 1x the game's own
    // 4K pass runs again and costs what the higher size saves. Only settings never saved follow this.
    public static bool LightGpu { get; set; }
    static Dictionary<string,string> Start()
    {
        var values = new Dictionary<string,string>(Defaults);
        if (LightGpu) { values["resolution"]="1.25"; values["upscale"]="auto"; }
        return values;
    }

    // The game's own shadow maps are part of the original lighting.
    // Retired controls must never leak in from an older INI or collection.json.
    internal static readonly string[] OriginalLighting =
    [
        "shadows=1", "shadow_soften=0", "contact_shadows=0", "env_shading=0",
        "gtao=0", "water_caustics=0", "ssgi=0", "ssr=0"
    ];

    static readonly string[] LegacyScales = ["1","1.25","1.3333","1.5","1.6667","1.875","2","2.25","2.5","3","3.3333","3.75","4"];
    static readonly string[] Toggle = ["0","1"];
    static readonly Dictionary<string,string[]> Choices = new()
    {
        ["output_resolution"]=["auto","desktop","1280x720","1920x1080","2560x1440","3840x2160"],
        ["scene_distance"]=["original","long","max"],
        ["contact_light"]=["original","natural"],
        ["sun_rays"]=["original","natural"],
        ["clouds"]=["original","detailed"],
        ["hidden_scenery"]=["plants","skip","original"],
        ["dynamic_resolution"]=["auto","original"],
        ["discord_presence"]=Toggle,
        ["resolution"]=LegacyScales,
        ["upscale"]=["auto","dlss_native","dlss_quality","dlss_balanced","dlss_performance",
                     "fsr4_native","fsr4_quality","fsr4_balanced","fsr4_performance",
                     "fsr3_native","fsr3_quality","fsr3_balanced","fsr3_performance",
                     "xess_native","xess_ultra_quality","xess_quality","xess_balanced","xess_performance","xess_ultraperf","off"],
        ["dlss_preset"]=["auto","k","m","j","l"],
        ["upscale_sharpness"]=["0","0.05","0.1","0.15","0.2","0.25","0.3","0.4","0.5","0.6","0.7","0.8","0.9","1"],
        ["upscale_mip_bias"]=["auto","0","-0.25","-0.5","-0.75","-1","-1.25","-1.5","-1.75","-2","-2.5","-3","-4","0.5","1"],
        ["anisotropy"]=["0","2","4","8","16"],
        ["tonemap"]=["native","gt7","agx","uchimura","pbr_neutral"],
        ["bloom_mode"]=["native","physical"],
        ["hdr"]=Toggle,
        ["hdr_peak_nits"]=["400","500","600","700","800","900","1000","1200","1400","1500","1600","2000","2500","3000","4000"],
        ["hdr_paper_white"]=["80","100","120","150","160","180","200","203","220","250","300","350","400","450","500"]
    };
    // XC3 3.0.0 field reference. Ounce requests 1536 x 864 in this pass.
    // Match nvn_dnb_GetOptimalSettings for pinned providers. Native and
    // dynamic modes may submit smaller scenes (1024 x 576 in the field).
    static RenderSize[] Sizes(string provider)
    {
        float ratio=provider switch
        {
            "dlss_balanced"=>1.72f,
            "fsr3_balanced" or "fsr4_balanced" or "xess_balanced"=>1.7f,
            "xess_ultra_quality"=>1.3f,
            "dlss_performance" or "fsr3_performance" or "fsr4_performance" or "xess_performance"=>2f,
            "xess_ultraperf"=>3f,
            _=>1.5f
        };
        int w=(int)(1536/ratio+.5f)&~1, h=(int)(864/ratio+.5f)&~1;
        // Keep the literal argument of old profiles whenever it produces
        // the requested size. Only offer targets within the engine limit.
        var entries=new List<RenderSize>();
        int[] heights=[576,720,768,864,960,1080,1152,1296,1440,1728,1920,2160,2304];
        foreach (string scale in LegacyScales)
        {
            float s=float.Parse(scale,System.Globalization.CultureInfo.InvariantCulture);
            int width=(int)(w*s+.5f), height=(int)(h*s+.5f);
            entries.Add(new(scale,width,height,heights.Contains(height)||s==4));
        }
        foreach (var height in heights)
        {
            if(height>4*h||entries.Any(x=>x.Height==height))continue;
            // Pick the centre of the overlap where each rounded dimension
            // matches 16:9. If the source aspect makes this impossible,
            // honour the height and expose the true width to the UI.
            int width=(int)Math.Round(height*16.0/9);
            double lo=Math.Max((height-.5)/h,(width-.5)/w);
            double hi=Math.Min((height+.5)/h,(width+.5)/w);
            double factor=hi-lo>0.000002 ? (lo+hi)/2 : (double)height/h;
            string scale=factor.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
            float s=float.Parse(scale,System.Globalization.CultureInfo.InvariantCulture);
            entries.Add(new(scale,(int)(w*s+.5f),(int)(h*s+.5f),true));
        }
        return entries.OrderBy(r=>r.Height).ToArray();
    }

    static readonly Dictionary<string,RenderSize[]> SizesByMode=
        Choices["upscale"].ToDictionary(k=>k,Sizes);

    static bool ValidResolution(string mode,string value) =>
        SizesByMode.TryGetValue(mode,out var sizes) && sizes.Any(r=>r.Scale==value);

    // What belongs to Xenoblade 3's own picture has no choices in Xenoblade 1, and its rows are not shown.
    static readonly string[] OnlyThree = ["hidden_scenery","dynamic_resolution","tonemap","bloom_mode"];
    internal static GraphicsOptions Options(string root, bool one=false)
    {
        var choices = new Dictionary<string,string[]>(Choices);
        if (one) foreach (var key in OnlyThree) choices[key] = [];
        // The Ounce backend falls back to FSR 3.1 without the corresponding runtime.
        string dir=Path.Combine(root,"runtime");
        bool xess=File.Exists(Path.Combine(dir,"libxess.dll"));
        bool dlss=File.Exists(Path.Combine(dir,PlatformFiles.DlssBridge)) && File.Exists(Path.Combine(dir,PlatformFiles.DlssLibrary));
        choices["upscale"]=Choices["upscale"].Where(x=>
            (xess||!x.StartsWith("xess_")) && (dlss||!x.StartsWith("dlss_")) && (Fsr4Files.Card||!Fsr4Files.Picked(x))).ToArray();
        choices["scene_distance"]=Choices["scene_distance"].Where(x=>x=="original" || File.Exists(Path.Combine(dir,"mae-distance-"+x+".bin"))).ToArray();
        if (!File.Exists(Path.Combine(root,one ? "xenoblade1_data" : "xenoblade3_data","pc_ui",PlatformFiles.Presence)))
            choices["discord_presence"] = [];
        // Visibility is a per-installation preference. A graphics reset must preserve it.
        var graphics = Start();
        graphics.Remove("discord_presence");
        return new(choices,graphics,SizesByMode);
    }

    public static Dictionary<string,string> LaunchValues(Dictionary<string,string>? saved)
    {
        var values = Start();
        if(saved!=null)
        {
            foreach(var (k,v) in saved)
                if(k!="resolution" && Defaults.ContainsKey(k) && Choices[k].Contains(v))
                    values[k]=v;
            if(saved.TryGetValue("resolution",out var scale) && ValidResolution(values["upscale"],scale))
                values["resolution"]=scale;
        }
        return values;
    }

    internal static Dictionary<string,string> Read(Dictionary<string,string>? saved, Func<string,string> fromIni)
    {
        var values=LaunchValues(saved);
        foreach(string k in Choices.Keys)
        {
            if(values.ContainsKey(k))continue;
            string value=fromIni(k);
            if(value.Length>0) values[k]=value;
        }
        return values;
    }

    internal static Dictionary<string,string> Edit(GraphicsOptions options,Dictionary<string,string> original,
        Dictionary<string,string>? submitted, Action<string,string> setIni)
    {
        var launch=LaunchValues(original);
        if(submitted==null) return launch;
        foreach(var (key,value) in submitted)
        {
            if (!original.TryGetValue(key,out string? previous) || !options.Choices.TryGetValue(key,out var allowed))
                throw new ArgumentException("Opção gráfica desconhecida.");
            if (value==previous)continue;
            if (key!="resolution" && !allowed.Contains(value)) throw new ArgumentException("Valor inválido para "+key+".");
            if (Defaults.ContainsKey(key)) launch[key]=value;
            else setIni(key,value);
        }
        if(!ValidResolution(launch["upscale"],launch["resolution"]))
            throw new ArgumentException("Resolução interna indisponível para este modo.");
        return launch;
    }
}