using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XC2.Core;

// Keep the two extra titles outside the XC2 installer, updater and save manager.
public sealed record LibraryPrefs(string DeExe = "", string Xc3Dir = "", bool MinimizeDe = true, bool MinimizeXc3 = true,
    Dictionary<string,string>? Xc3Launch = null);
public sealed record VideoProfile(string Window, string Fps, string Sync, string Latency, string Counter, string Revision,
    Dictionary<string,string>? Graphics = null);
public sealed record LibraryTitle(string Id, bool Installed, string Folder, bool Running, bool Minimize, VideoProfile? Video, GraphicsOptions? Controls=null, string? Place=null, string[]? Texts=null, string? Text=null);

public sealed class Trilogy
{
    public const string Third = "xc3", First = "de";
    readonly string file;
    readonly string project;
    LibraryPrefs prefs;
    string? configVersion;
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public Trilogy(string projectRoot, string data)
    {
        project = projectRoot;
        file = Path.Combine(data, "collection.json");
        var dataBytes = File.Exists(file) ? File.ReadAllBytes(file) : null;
        configVersion=dataBytes==null?null:Revision(dataBytes);
        prefs = dataBytes!=null ? JsonSerializer.Deserialize<LibraryPrefs>(File.ReadAllText(file), Json)
            ?? throw new InvalidDataException("Não foi possível ler collection.json.") : new();
    }

    static bool Real(string file) => File.Exists(file) && new FileInfo(file).Length > 0;
    static bool InstalledDe(string? path) => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path)
        && (PlatformFiles.IsLinux || Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
        && !new[]{PlatformFiles.Launcher,PlatformFiles.Game,PlatformFiles.Three}.Contains(Path.GetFileName(path),StringComparer.OrdinalIgnoreCase)
        && Real(path);

    public static bool InstalledXc3(string? root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root)) return false;
        return new[]{ "runtime/"+PlatformFiles.Three, "xenoblade3.ini", PlatformFiles.ThreeAot, "xenoblade3.abi",
            "xenoblade3_data/exefs/main", "xenoblade3_data/addons/010074f013263009.romfs" }.All(p => Real(Path.Combine(root,p)));
    }
    string ThirdRoot()
    {
        if (!string.IsNullOrEmpty(prefs.Xc3Dir)) return prefs.Xc3Dir;
        return new[] { Path.Combine(project,"XC3-PC","lab60"),Path.Combine(project,"games","XC3","lab60"),Path.Combine(project,"games","XC3"),
            Path.GetFullPath(Path.Combine(project,"..","Xenoblade 3","XC3-PC","lab60")) }.FirstOrDefault(InstalledXc3) ?? "";
    }
    static void CheckId(string id)
    {
        if (id is not (First or Third)) throw new InvalidOperationException("Escolha um jogo da coleção.");
    }
    static bool Active(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        var list = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path));
        try { return list.Any(p => !p.HasExited); }
        finally { foreach (var p in list) p.Dispose(); }
    }
    public LibraryTitle Inspect(string id)
    {
        CheckId(id);
        if (id == First)
        {
            bool exists = InstalledDe(prefs.DeExe);
            return new(id,exists,exists ? Path.GetDirectoryName(prefs.DeExe)! : "",exists && Active(prefs.DeExe),prefs.MinimizeDe,null);
        }
        var dir = ThirdRoot();
        bool present = InstalledXc3(dir);
        var running = Active(PlatformFiles.Three);
        VideoProfile? profile = null;
        if (present)
        {
            try { profile = ReadProfile(Path.Combine(dir,"xenoblade3.ini")); }
            catch (Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException)
            { LauncherLog.Write("collection INI: " + e.Message); }
        }
        return new(id,present,present ? dir : "",running,prefs.MinimizeXc3,profile, present ? CollectionGraphics.Options(dir) : null, null, present ? Texts(dir) : null, present ? Text(dir) : null);
    }

    // The Portuguese text of Xenoblade 3: which files this copy has, and the one its .ini asks for
    static string[] Texts(string dir)
    {
        bool west=Real(Path.Combine(dir,"runtime","xc3-ptbr.bin")), east=Real(Path.Combine(dir,"runtime","xc3-ptbr-jp.bin"));
        return !west && !east ? [] : [..west ? new[]{"pt-br"} : [], ..east ? new[]{"pt-br-jp"} : [], "off"];
    }
    static readonly Regex TextLine=new(@"(?mi)^([ \t]*translation[ \t]*=[ \t]*)([^;\s]*)");
    static string? Text(string dir)
    {
        var texts=Texts(dir);
        if(texts.Length==0) return null;
        try { var m=TextLine.Match(File.ReadAllText(Path.Combine(dir,"xenoblade3.ini"))); return m.Success && texts.Contains(m.Groups[2].Value) ? m.Groups[2].Value : texts[0]; }
        catch(IOException) { return texts[0]; }
    }
    /// <summary>Portuguese goes over the game's English, so choosing it also chooses English; leaving it goes back to the person's language.</summary>
    public void ChooseText(string text, string language)
    {
        var info=Inspect(Third);
        if(!info.Installed) throw new InvalidOperationException("Localize o jogo primeiro.");
        if(info.Running) throw new InvalidOperationException("Feche o jogo primeiro.");
        if(info.Texts?.Contains(text)!=true) throw new ArgumentException("Opção inválida.");
        string path=Path.Combine(info.Folder,"xenoblade3.ini");
        var old=File.ReadAllBytes(path);
        string ini=new UTF8Encoding(false,true).GetString(old);
        if(TextLine.IsMatch(ini)) ini=TextLine.Replace(ini,m=>m.Groups[1].Value+text,1);
        else
        {
            var head=Regex.Match(ini,@"(?mi)^[ \t]*\[display\][^\r\n]*(\r?\n)");
            ini=head.Success ? ini.Insert(head.Index+head.Length,"translation="+text+head.Groups[1].Value) : "[Display]\r\ntranslation="+text+"\r\n"+ini;
        }
        ini=new Regex(@"(?mi)^([ \t]*language[ \t]*=[ \t]*)[^;\s]+").Replace(ini,m=>m.Groups[1].Value+(text=="off" ? language : "1"),1);
        var edited=Encoding.UTF8.GetBytes(ini);
        if(!edited.AsSpan().SequenceEqual(old)) Atomic(path,edited,Revision(old));
    }

    static void Atomic(string path, byte[] bytes, string? expected=null)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp,bytes);
            if (expected != null && Revision(File.ReadAllBytes(path)) != expected)
                throw new InvalidOperationException("Os ajustes mudaram fora do launcher. Confira e aplique de novo.");
            File.Move(temp,path,true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    void Commit(LibraryPrefs next)
    {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(next,Json);
        if(configVersion==null && File.Exists(file))
            throw new IOException("Os ajustes mudaram fora do launcher. Confira e aplique de novo.");
        Atomic(file,bytes,configVersion);
        configVersion=Revision(bytes);
        prefs=next;
    }
    public void Locate(string id, string selected)
    {
        CheckId(id);
        if (Inspect(id).Running) throw new InvalidOperationException("Feche o jogo primeiro.");
        string full=Path.GetFullPath(selected);
        if(id == First)
        {
            if (!InstalledDe(full) || string.Equals(Environment.ProcessPath,full,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Esse arquivo não é o programa do Definitive Edition.");
            Commit(prefs with { DeExe=full });
        }
        else
        {
            string dir = new[]{full,Path.Combine(full,"lab60"),Path.Combine(full,"XC3-PC","lab60")}
                .FirstOrDefault(InstalledXc3) ?? throw new InvalidOperationException("Essa pasta não tem o Xenoblade Chronicles 3.");
            Commit(prefs with { Xc3Dir=dir, Xc3Launch=dir.Equals(ThirdRoot(),StringComparison.OrdinalIgnoreCase)
                ? prefs.Xc3Launch : null });
        }
    }
    public void Minimize(string id,bool value)
    {
        CheckId(id);
        Commit(id==Third ? prefs with { MinimizeXc3=value } : prefs with { MinimizeDe=value });
    }

    static string Revision(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    static string GetValue(string text,string key) =>
        Regex.Match(text,@"(?mi)^[ \t]*"+key+@"[ \t]*=[ \t]*([^;\s]+)").Groups[1].Value;
    string ProfileVersion(byte[] ini)
    {
        var launch=CollectionGraphics.LaunchValues(prefs.Xc3Launch);
        return Revision(ini)+"."+Revision(JsonSerializer.SerializeToUtf8Bytes(launch));
    }
    VideoProfile ReadProfile(string path)
    {
        byte[] bytes=File.ReadAllBytes(path);
        var text = new UTF8Encoding(false,true).GetString(bytes);
        return new(GetValue(text,"window_mode"),GetValue(text,"fps_limit"),GetValue(text,"vsync"),
            GetValue(text,"low_latency"),GetValue(text,"show_fps"),ProfileVersion(bytes),
            CollectionGraphics.Read(prefs.Xc3Launch,k=>GetValue(text,k)));
    }
    public void Apply(VideoProfile v)
    {
        var info=Inspect(Third);
        if (!info.Installed || info.Video==null) throw new InvalidOperationException("Confira o arquivo xenoblade3.ini.");
        if (info.Running) throw new InvalidOperationException("Feche o jogo primeiro.");
        if (configVersion!=(File.Exists(file)?Revision(File.ReadAllBytes(file)):null))
            throw new IOException("Os ajustes mudaram fora do launcher. Confira e aplique de novo.");
        if (v.Revision!=info.Video.Revision) throw new InvalidOperationException("Os ajustes mudaram fora do launcher. Confira e aplique de novo.");
        var path=Path.Combine(info.Folder,"xenoblade3.ini");
        if (new FileInfo(path).LinkTarget!=null) throw new IOException("O INI deve ser um arquivo próprio da instalação.");
        var old=File.ReadAllBytes(path);
        var text=new UTF8Encoding(false,true).GetString(old);
        void Set(string key,string value)
        {
            var expr=new Regex(@"(?mi)^([ \t]*"+key+@"[ \t]*=[ \t]*)[^;\s]+");
            if (expr.Matches(text).Count!=1) throw new InvalidDataException("Verifique a opção "+key+" no INI.");
            text=expr.Replace(text,m=>m.Groups[1].Value+value);
        }
        var before=info.Video;
        void Change(string key,string value,string original,params string[] options)
        {
            if (value==original) return;
            if (!options.Contains(value)) throw new ArgumentException("Opção inválida para "+key+".");
            Set(key,value);
        }
        Change("window_mode",v.Window,before.Window,"windowed","borderless","fullscreen");
        if(v.Window!=before.Window) Set("fullscreen",v.Window=="windowed" ? "0":"1");
        Change("fps_limit",v.Fps,before.Fps,"30","60","90","120","game");
        if(v.Fps!=before.Fps) Set("vi_refresh",v.Fps is "90" or "120" ? v.Fps:"60");
        Change("vsync",v.Sync,before.Sync,"0","1","2");
        Change("low_latency",v.Latency,before.Latency,"0","1","2");
        Change("show_fps",v.Counter,before.Counter,"0","1");
        var launch=CollectionGraphics.Edit(info.Controls!,before.Graphics!,v.Graphics,Set);
        if(ProfileVersion(old)!=v.Revision) throw new IOException("Os ajustes mudaram fora do launcher. Confira e aplique de novo.");
        var edited=Encoding.UTF8.GetBytes(text);
        bool updateIni=!edited.AsSpan().SequenceEqual(old);
        bool updateLaunch=launch.Any(pair=>pair.Value!=before.Graphics![pair.Key]);
        if(!updateIni&&!updateLaunch)return;
        if(Inspect(Third).Running)throw new InvalidOperationException("Feche o jogo primeiro.");
        if(updateIni)
        {
            Atomic(Path.Combine(Path.GetDirectoryName(file)!,"last-xc3.ini.bak"),old);
            Atomic(path,edited,Revision(old));
        }
        if(updateLaunch)
        {
            try { Commit(prefs with { Xc3Launch=launch }); }
            catch
            {
                if(updateIni)Atomic(path,old,Revision(edited));
                throw;
            }
        }
    }

    public ProcessStartInfo StartInfo(string id)
    {
        var info=Inspect(id);
        if (!info.Installed) throw new InvalidOperationException("Localize o jogo primeiro.");
        if (info.Running) throw new InvalidOperationException("O jogo já está aberto.");
        if (id==First) return new ProcessStartInfo(prefs.DeExe){WorkingDirectory=info.Folder, UseShellExecute=false};
        string dir=info.Folder;
        string runtime=Path.Combine(dir,"runtime");
        var start=new ProcessStartInfo(Path.Combine(runtime,PlatformFiles.Three)){WorkingDirectory=runtime,UseShellExecute=false};
        start.ArgumentList.Add("--game="+Path.Combine(dir,"xenoblade3"));
        var graphics=CollectionGraphics.LaunchValues(prefs.Xc3Launch);
        // the farther scenery comes in files of its own: without them the game's distances, not a refusal
        if (graphics["scene_distance"] != "original" && !File.Exists(Path.Combine(runtime, "mae-distance-" + graphics["scene_distance"] + ".bin")))
            graphics["scene_distance"] = "original";
        foreach(var (key,value) in graphics)
            if(key!="scene_distance" && key!="contact_light" && key!="sun_rays" && key!="clouds" && key!="hidden_scenery" && key!="dynamic_resolution" && key!="discord_presence") start.ArgumentList.Add("--"+key+"="+value);
        start.Environment.Remove("SNX_XC3_DISTANCE");
        foreach(var setting in CollectionGraphics.OriginalLighting)
            start.ArgumentList.Add("--"+setting);
        bool present = graphics["discord_presence"]=="1" &&
            Real(Path.Combine(dir,"xenoblade3_data","pc_ui",PlatformFiles.Presence));
        start.ArgumentList.Add("--discord_presence="+(present ? "1" : "0"));
        start.Environment.Remove("SNX_MARINE_TITLE");
        if (present) start.Environment["SNX_MARINE_TITLE"]="xc3";
        // Do not inherit graphics experiments from the launcher process.
        foreach(var key in new[]{"SNX_TONEMAP","SNX_BLOOM_MODE","SNX_SHADOW_SOFTEN","SNX_CONTACT_SHADOWS",
            "SNX_ENV_SHADING","SNX_GTAO","SNX_WATER_CAUSTICS","SNX_SSGI","SNX_SSR"})
            start.Environment.Remove(key);
        foreach(var key in new[]{"SNX_XC3_FPS","SNX_XC3_MAE_TRACE","SNX_XC3_OPTIONS_TRACE","SNX_FRAME_TIMES"})
            start.Environment.Remove(key);
        start.Environment["SNX_OVERLAY"]="0";
        start.Environment["SNX_XC3_MAE"]="1";
        start.Environment["SNX_XC3_MAE_PACE"]="2";
        start.Environment["SNX_XC3_GPU_CB"]="live";
        // The legacy v29 and other XC3 installations keep their own command path.
        using (var game=File.OpenRead(start.FileName))
        {
            // MAE 2.2 reads fps_limit directly, including live changes. Keep
            // the quality arguments and the 2.1 fallback exactly as before.
            const string lodPilot = "A9B55444F78972E8C5E6C37456BD5B864DE351CDE9BF9E2DA30AB81278314B43";
            // Match each known XC3 build once for both the scene pack and the MAE launch flags.
            const string rangePilot = "36C99F263841907C43E2159A70A0B0D23D4A6E35F7D7FD9BE6EB108C57A80E64";
            const string maeRelease = "85098B04D6B743E645BCBAFE8336020331B6B6B249E4163C585708AF97A61A98";
            const string maePtBr = "0902605602117FA7EED2122C086FF8204A1317271D262CF797BF2EE431006168";
            const string maePtBrEsc = "693AD74C82B95E5BDDB604E1D23EDF785333BD70D4984BC362B7672214ABEB2F";
            const string maeFoliage = "91E9F1436901D82DC8240C1D2FE836B04FF131CB6BE6F21787BC9CFCD89BC662";
            const string maeTrees = "243F250FC948A1B5AECD9DA1ECAB51F631C04747C58CA4A6A32F8696B51ACB23";
            const string maeDetail = "E2743D47A33EE0EFE963D2819A0E85BEAC565DA6E84908EA8B0A463DF1537F50";
            const string maeLean = "5785356CA4C3CB1C475900C1CA9AC0C06105D62D7D41D978AACA298F9F74CD09";
            const string maeBoth = "5221B51AB629B5EE286C716F949DD5FBEF364F53D6B424680A71334DAFF6DACE"; // the one engine for both games, with the generator inside
            const string maeAny = "E12FE8503AAC33EB267D74C7B626B4BB9394013645E096E05B353E85AEE9A257"; // the same source for every processor from 2013 on: what the package takes to other computers
            const string maeLinux = "0DB282277B4752A532D1CE90CF2242E470E0ECD9906C9B54E394117092D99307"; // the same source, for Linux
            const string maeFigures2 = "5B3B840C2726BFE967A4B3D992A1B28107209AA0BE817073C4D019252966E90B";
            const string maeFigures = "D90C1B58F8F2A2C59D75BCD26DF27519FA30F1F65506C035C684055162C63F47";
            const string maeDynamic = "0FF8FA007E5C48B4B932D42FF4EDCE0296C9C4639FDF1380F9DAFCFC01F0A364";
            const string maeBanners = "6EA69E366E2C48B7B152E564B1B47E7E6D97290753B2CC4804C0FFA2A5B52241";
            const string maeHidden = "2F9A086642C4C57C71959011B1F442E30AC216A6F0F6F5CA15C7DF23EC066B22";
            const string maeCatalog = "5966D73B33A1CBDE4F447B20F08D62F66823C779F48E398F43E4B27622D9D3E8";
            const string maeTravel = "549A0950EDE4351F476CD11C2845E8B2FA0393EFEBA6D9F17355A33D0195C431";
            const string maeSparks = "A297D233301ED036D792BF4CADAA27BE4F2A20E4769165E63C78AF1FC24CC186";
            const string maeClouds = "E3335F7CEB4A316D0A08528B64B81A2D9CEBF10D5801B0279C5329875B251CA4";
            const string maeRays = "851F44DB0A37E922FBCC974BF8A82B2489ACB4B5294549FB69163C3CC8B39E03";
            const string maeLight = "0B677AA0016544D3298934AFC9E934262F5D33AEFF93A966FF3776923A431E98";
            const string maeClock = "AACE51E4091DA5AC7F7184FC96A912AED827109A52AF03653CE094420092DC95";
            const string maeScene = "3B03420361FD63D4C5256CB0140740A0572BD3BCEA46188EA907F084D737D588";
            const string maeGrass = "DCF2A1FCDB304981E22C3B742CAC2DE99EBE540D9BEDEBF12C8035AE80AAD439";
            const string maeNative = "662281B89B17FB20A9367923C1D5811C2B8DC7AAC5CDCD17F0AF96CDE57D95FF";
            const string maeSmooth = "767D42353DA9301D9FA4974240FBDE33E1F732888987A2BDF80D6EC49E390997";
            const string maeGeometryHdr = "BEF6A68B5C7EF32F9746F646E2F0A5CCBC8DED300DF5FC8206FA7D3FA8350245";
            string buildHash = Convert.ToHexString(SHA256.HashData(game));
            if (buildHash == maeLinux) buildHash = maeAny; // it does what that one does
            // Occlusion and short sun shadows computed from the scene, in place of the game's own. Older builds
            // give these two values another meaning, so they stay off there.
            if (buildHash is (maeLight or maeRays or maeClouds or maeSparks or maeTravel or maeCatalog or maeHidden or maeBanners or maeDynamic or maeFigures or maeFigures2 or maeLean or maeBoth or maeAny) && graphics["contact_light"] == "natural")
                foreach (var (off, on) in new[]{("--gtao=0","--gtao=2"),("--contact_shadows=0","--contact_shadows=2")})
                    start.ArgumentList[start.ArgumentList.IndexOf(off)] = on;
            // The sun's light in the air. Older builds do not know the argument.
            if (buildHash is maeRays or maeClouds or maeSparks or maeTravel or maeCatalog or maeHidden or maeBanners or maeDynamic or maeFigures or maeFigures2 or maeLean or maeBoth or maeAny)
                start.ArgumentList.Add("--sun_shafts=" + (graphics["sun_rays"] == "natural" ? "1" : "0"));
            // The sky's clouds with the finer layers of their own noise.
            if (buildHash is maeClouds or maeSparks or maeTravel or maeCatalog or maeHidden or maeBanners or maeDynamic or maeFigures or maeFigures2 or maeLean or maeBoth or maeAny)
                start.ArgumentList.Add("--cloud_quality=" + (graphics["clouds"] == "detailed" ? "1" : "0"));
            // XC3 053 writes only 12 points into the 4x4 focus grid. Scaling it
            // feeds empty cells to the focus reduction. An explicit list replaces
            // the runtime defaults, so keep both boot/loading exceptions too.
            if (buildHash is maeGeometryHdr or maeFoliage or maeTrees or maeDetail or maeSmooth or maeNative or maeGrass or maeScene or maeClock or maeLight or maeRays or maeClouds or maeSparks or maeTravel or maeCatalog or maeHidden or maeBanners or maeDynamic or maeFigures or maeFigures2 or maeLean or maeBoth or maeAny)
                start.Environment["SNX_VK_NATIVE_SIZES"] = "3840x2160,3072x1728,4x4";
            // Only the native DLAA path supplies matching coverage, depth and output grids.
            start.Environment.Remove("SNX_XC3_LEAF_RESOLVE");
            if ((buildHash is maeFoliage or maeTrees or maeDetail or maeSmooth or maeNative or maeGrass or maeScene or maeClock or maeLight or maeRays or maeClouds or maeSparks or maeTravel or maeCatalog or maeHidden or maeBanners or maeDynamic or maeFigures or maeFigures2 or maeLean or maeBoth or maeAny) && graphics["upscale"] == "dlss_native")
                start.Environment["SNX_XC3_LEAF_RESOLVE"] = "1";
            bool supportsRange = buildHash is rangePilot or maeRelease or maePtBr or maePtBrEsc or maeGeometryHdr or maeFoliage or maeTrees or maeDetail or maeSmooth or maeNative or maeGrass or maeScene or maeClock or maeLight or maeRays or maeClouds or maeSparks or maeTravel or maeCatalog or maeHidden or maeBanners or maeDynamic or maeFigures or maeFigures2 or maeLean or maeBoth or maeAny;
            // Scenery wholly behind something else is left undrawn: by default only the distant plants and stones
            // the longer view adds, all of it if chosen.
            start.Environment.Remove("SNX_XC3_CULL");
            if ((buildHash is maeHidden or maeBanners or maeDynamic or maeFigures or maeFigures2 or maeLean or maeBoth or maeAny) && graphics["hidden_scenery"] == "skip")
                start.Environment["SNX_XC3_CULL"] = "1";
            if (buildHash is (maeDynamic or maeFigures or maeFigures2 or maeLean or maeBoth or maeAny) && graphics["hidden_scenery"] == "plants")
                start.Environment["SNX_XC3_CULL"] = "plants";
            // The finer figures were withdrawn (clothes went black in play): never let the switch in from outside.
            start.Environment.Remove("SNX_XC3_MESH");
            // The scene's inner size follows the card's measured time; the upscaler's output does not change.
            start.Environment.Remove("SNX_XC3_DRS");
            if (buildHash is (maeDynamic or maeFigures or maeFigures2 or maeLean or maeBoth or maeAny) && graphics["dynamic_resolution"] == "auto" && graphics["upscale"] == "dlss_native")
                start.Environment["SNX_XC3_DRS"] = "1";
            // Maximum also keeps the best meshes of characters and enemies eight times farther
            // and animates distant ones every frame. Only this build knows the options.
            start.Environment.Remove("SNX_XC3_DETAIL");
            start.Environment.Remove("SNX_XC3_DETAIL_STEP");
            if ((buildHash is maeDetail or maeSmooth or maeNative or maeGrass or maeScene or maeClock or maeLight or maeRays or maeClouds or maeSparks or maeTravel or maeCatalog or maeHidden or maeBanners or maeDynamic or maeFigures or maeFigures2 or maeLean or maeBoth or maeAny) && graphics["scene_distance"] == "max")
            {
                start.Environment["SNX_XC3_DETAIL"] = "8";
                start.Environment["SNX_XC3_DETAIL_STEP"] = "1";
            }
            if (graphics["scene_distance"] is "long" or "max")
            {
                const string longPack = "327EA0AC3B8D7E6D0174DECBF5246C717FFBF153F1BE8CA540EE04FF21647D8C";
                const string fullPack = "DECA4236CFB1B56F8AB05DC698EDF6E0A0A7C064CDDB135EC85F8A5888E961AD";
                const string pairsPack = "A891058F22E1B4F1DBF29C871F14CA9DAF7C0D6DDC823D2A2CD8BC5FFAB8D770";
                // Campaign and Future Redeemed: scenery keeps its best mesh, grass reaches 100 units.
                const string shapePack = "13CA75705A23C43A54EC3D0484E713BE55A0CD989646E597E86598A3E20F9AD1";
                // Same fixed shapes, native reach for small props, grass to 70 units: lighter on the CPU in open fields.
                // Grass to 100 units, flowers and stones farther, small props at their own reach: campaign and expansion alike.
                // Every object three times farther with its render tree, grass to 200 units: campaign and expansion alike.
                const string widePack = "9CF82F55334989469C818CBED0BDE9585BD5BDAA9D19CFA97DFC284F8AB9789B";
                const string fieldPack = "3E1CB3E39E8AC451359492231C659B329C41A9998DE6FEE771E0ED3DE5ECD1A9";
                const string balancedPack = "8165DB29591A6667BB9CFA12092A67BFF40BF66A33C80FF6AA690398DADD99E6";
                var level = graphics["scene_distance"];
                string path = Path.Combine(runtime, "mae-distance-" + level + ".bin");
                if (!supportsRange)
                    throw new InvalidOperationException("Esta versão do XC3 ainda não foi validada para distância ampliada. Atualize o launcher ou selecione Original.");
                if (!File.Exists(path))
                    throw new InvalidOperationException($"Falta o pacote {Path.GetFileName(path)}. Restaure o arquivo ou selecione Original.");
                using var pack = File.OpenRead(path);
                string packHash = Convert.ToHexString(SHA256.HashData(pack));
                bool supported = level == "long" ? packHash == longPack : packHash is fullPack or pairsPack or shapePack or balancedPack or fieldPack or widePack;
                if (!supported)
                    throw new InvalidOperationException($"O pacote {Path.GetFileName(path)} não corresponde ao perfil selecionado. Restaure o arquivo ou selecione Original.");
                start.Environment["SNX_XC3_DISTANCE"] = path;
            }
            start.Environment.Remove("SNX_XC3_LOD_MODEL");
            start.Environment.Remove("SNX_XC3_LOD_PREDICT");
            if(supportsRange || buildHash is lodPilot)
            {
                // Opt in only for known XC3 builds. Legacy installs keep their existing launch path.
                foreach (var key in new[]{"SNX_XC3_CHAINS","SNX_XC3_CPU_GAPS","SNX_XC3_MAPPINGS","SNX_XC3_GEOMETRY",
                    "SNX_XC3_PIXELS","SNX_KERNEL_SPIN_US"}) start.Environment.Remove(key);
                string model = Path.Combine(runtime,"mae-lod-xc3-300.txt");
                if(File.Exists(model))
                {
                    start.Environment["SNX_XC3_LOD_MODEL"]=model;
                    start.Environment["SNX_XC3_LOD_PREDICT"]=Path.Combine(runtime,"mae-lod-ultimo.csv");
                }
            }
            if(supportsRange || buildHash is lodPilot or
                "E3E385F0C7868FFD85308D7193C857583DDED010DA2163DFB84D60B0FE664CA8" or
                "B9311E778E618B3A33F827CF3376F86DDDD5BAFDEDB481A83097ED56BF07BE9E")
            {
                start.Environment["SNX_XC3_GPU_CB"]="ahead";
                start.Environment["SNX_XC3_MAE_PR"]="1";
                start.Environment["SNX_MAE2"]="observe";
                start.Environment["SNX_MAE2_LEARN"]="1";
                start.Environment["SNX_MAE2_QUERY"]="active";
                start.Environment.Remove("SNX_MAE2_EVENTS");
                start.Environment.Remove("SNX_MAE2_TRACE");
            }
        }
        start.Environment["SNX_XC3_FPS_STATS"]="1";
        return start;
    }
    /// <summary>A copy the launcher has just installed.</summary>
    public void Adopt(string folder)
    {
        if (!InstalledXc3(folder)) throw new InvalidOperationException("A instalação terminou, mas faltam arquivos do jogo.");
        Commit(prefs with { Xc3Dir=folder, Xc3Launch=null });
    }
    public Process Start(string id)
    {
        if (id==Third) CpuCheck.Require();
        var plan=StartInfo(id);
        if(id==Third)
        {
            // Match the manual session marker, preserving an existing progress lock byte for byte.
            var marker=Path.Combine(ThirdRoot(),"manual.lock");
            if(!File.Exists(marker))
            {
                using var stream=new FileStream(marker,FileMode.CreateNew,FileAccess.Write);
                stream.Write("Sessao manual. Preservar saves do laboratorio.\r\n"u8);
            }
        }
        return Process.Start(plan) ?? throw new InvalidOperationException("Não foi possível abrir o jogo.");
    }
}
