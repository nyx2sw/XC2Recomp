using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using XC2.Core;

namespace XC2.Launcher;

public sealed partial class Backend
{
    readonly object libraryLock = new();
    Trilogy? trilogy;
    Process? external;
    int started;
    ThreeSetup? setupMaker;
    static bool HasDlss(string game) => File.Exists(Path.Combine(game,"runtime",PlatformFiles.DlssLibrary));
    string? dlssThree; // how far the download is, while there is one
    void FetchDlssThree(string game)
    {
        if(dlssThree!=null) return;
        dlssThree="0%";
        _ = Task.Run(async () =>
        {
            string? say=null; bool bad=false;
            try { await DlssDownloader.DownloadOfficialAsync(Path.Combine(game,"runtime"),p=>{ dlssThree=Math.Round(p.Percent)+"%"; host.Post(JsonSerializer.Serialize(new {t="dlss3",at=dlssThree},JsonOpts)); },CancellationToken.None); say="DLSS instalado."; }
            catch(Exception ex) { LauncherLog.Write("dlss of 3: "+ex.Message); bad=true; say="Não foi possível baixar o DLSS. Confira a internet e tente de novo."; }
            dlssThree=null;
            lock(libraryLock) try { SendCollection(say,bad); } catch(Exception ex) { LauncherLog.Write("dlss of 3 end: "+ex.Message); }
        });
    }
    int fsr4Busy;
    /// <summary>FSR 4 was picked: AMD's libraries come from AMD's GitHub, once. Until then, and without them, the game uses FSR 3.1.</summary>
    void FetchFsr4(string folder, string? upscale)
    {
        if(!Fsr4Files.Picked(upscale) || !Fsr4Files.Card || !Directory.Exists(folder) || Fsr4Files.Ready(folder)) return;
        if(Interlocked.Exchange(ref fsr4Busy,1)==1) return;
        string[] all=[install.InstallDir,..new[]{Trilogy.First,Trilogy.Third}.Select(id=>Path.Combine(trilogy?.Inspect(id).Folder ?? "","runtime"))];
        Toast("Baixando o FSR 4 da AMD (36 MB). Enquanto isso, o jogo usa FSR 3.1.");
        _ = Task.Run(async () =>
        {
            try { await Fsr4Files.Fetch(folder,all.Where(x=>x!=folder),_=>{ },CancellationToken.None); Toast("FSR 4 instalado. Vale na próxima vez que o jogo abrir."); }
            catch(Exception ex) { LauncherLog.Write("fsr4: "+ex); Toast("Não foi possível baixar o FSR 4. O jogo continua no FSR 3.1. Confira a internet e escolha FSR 4 de novo.","error",isError:true); }
            finally { Interlocked.Exchange(ref fsr4Busy,0); }
        });
    }
    ThreeSaves.Found[]? savesAround; // looked for once: some emulators keep thousands of folders
    ThreeSetup SetupThree => setupMaker ??= MakeSetup();
    ThreeSetup? setupOneMaker;
    ThreeSetup SetupOne => setupOneMaker ??= MakeSetupOne();
    static Stream? Inside(string name) => typeof(Backend).Assembly.GetManifestResourceNames().FirstOrDefault(n => n.Replace('\\','/') == name) is {} found ? typeof(Backend).Assembly.GetManifestResourceStream(found) : null;
    ThreeSetup MakeSetupOne()
    {
        var made=new ThreeSetup(projectRoot, () => Lang.Current, name => Inside("xc1/"+name) ?? Inside(name), one: true);
        made.Unpack();
        return made;
    }
    ThreeSetup SetupFor(string id) => id==Trilogy.First ? SetupOne : SetupThree;
    bool AnySetup => SetupThree.Running || SetupOne.Running;
    ThreeSetup MakeSetup()
    {
        var made=new ThreeSetup(projectRoot, () => Lang.Current, name => Inside("xc3/"+name) ?? Inside(name));
        made.Unpack();
        try { if(config.SetupThreeTarget is {Length:>0} place) made.SetTarget(place); } // where one was left in the middle
        catch(Exception ex) { LauncherLog.Write("setup3 place: "+ex.Message); }
        return made;
    }
    void SendSetup(string id) => host.Post(JsonSerializer.Serialize(new {t="setup3", id, setup=SetupFor(id).View()},JsonOpts));
    readonly GameAudioThree audioThree = new(LauncherPaths.MediaCacheDir), audioOne = new(LauncherPaths.MediaCacheDir, one: true);

    // The pictures of the first screen, on a computer that never had them. The screen does not wait: they come in when they arrive.
    void BringArt()
    {
        string folder=Path.Combine(LauncherPaths.DataDir,"collection-art");
        if(CollectionArt.Complete(folder)) return;
        _ = Task.Run(async () => { if(await CollectionArt.EnsureAsync(folder)) host.Post("{\"t\":\"art\"}"); });
    }

    void SendCollection(string? notice=null, bool error=false)
    {
        var de = trilogy!.Inspect(Trilogy.First);
        var three = trilogy.Inspect(Trilogy.Third);
        if(SetupOne.Running) de=de with {Running=false};
        if(PreparingTitle is {} effects) { if(effects==Trilogy.First) de=de with {Running=false}; if(effects==Trilogy.Third) three=three with {Running=false}; }
        if(SetupThree.Running) three=three with {Running=false}; // the engine is making the game's code: it is not the game
        content.PreviewFolder=three.Folder;
        content.PreviewFolderOne=de.Folder;
        var saves=CollectionSlots.Scan(three.Folder);
        var current=GameInstall.Inspect(install.InstallDir,projectRoot,computeHashes:false);
        var two=new LibraryTitle("xc2", current.IsReadyToPlay, current.InstallDir, playing || PreparingTitle!="xc2" && GameRunner.IsGameRunning(), false, null, Place:PlaceInTwo(current.SaveUserDir));
        BringArt();
        host.Post(JsonSerializer.Serialize(new {t="collection", titles=new[]{de,two,three}, saves, savesOne=CollectionSlots.ScanOne(de.Folder), notice,error,
            music=new {on=config.MusicEnabled, level=config.SoundLevel, track=config.MusicTrackThree, tracks=audioThree.List(three.Folder)},
            musicOne=new {on=config.MusicEnabled, level=config.SoundLevel, track=config.MusicTrackOne, tracks=audioOne.List(de.Folder)},
            steam=SteamIntegration.DiscoverAccounts().Select(a=>new{user=a.UserId,name=a.PersonaName,open=a.IsSteamRunning,games=a.Games}),
            setup=three.Installed && !SetupThree.Running ? null : SetupThree.View(),
            setupOne=(de.Installed || !SetupOne.HasEngine) && !SetupOne.Running ? null : SetupOne.View(),
            guide=new {presets=ThreePresets.For(hardware,!three.Installed || HasDlss(three.Folder),!three.Installed || File.Exists(Path.Combine(three.Folder,"runtime","mae-distance-long.bin"))), dlss=!three.Installed || !hardware.IsNvidiaRtx || HasDlss(three.Folder) ? null : dlssThree ?? "", saves=three.Installed ? ThreeSaves.Count(three.Folder) : 0, found=three.Installed ? savesAround ??= ThreeSaves.Detect() : []}},JsonOpts));
    }

    // Where the last adventure in Alrest stopped, for the shelf. The save is only read again when it changes.
    (string File,DateTime Time,bool Names,string? Text) placeKept;
    string? PlaceInTwo(string saves)
    {
        try
        {
            string file=Path.Combine(saves,"bf2savefile.sav");
            if(!File.Exists(file))return null;
            var time=File.GetLastWriteTimeUtc(file);bool names=IsJpNamesActive();
            if(placeKept.File!=file || placeKept.Time!=time || placeKept.Names!=names)
            {
                var save=SaveParser.ParseFile(file,jpNames:names);
                placeKept=(file,time,names,save.IsValid ? save.LandmarkName+" · "+save.PlayTimeFormatted : null);
            }
            return placeKept.Text;
        }
        catch(Exception e){LauncherLog.Write("collection place: "+e.Message);return null;}
    }

    // A test of the whole installation, in a place given from outside and nowhere else
    static bool QaSetup(JsonNode request) =>
        Environment.GetEnvironmentVariable("XC3_LAUNCHER_QA") is {Length:>0} place &&
        ((string?)request["action"] is "setup" or "setupFile" or "setupStart" or "setupCancel" or "video" or "importSave" or "play" or "prepareSkip" or "prepareStop" or "steamAdd" or "steamRemove" or "text" or "battleVoice" or "muteUnfocused" or "chainAttackMusic" or "controllerPrompts" or "diagZip" ||
         (string?)request["action"]=="setupTarget" && string.Equals((string?)request["path"],place,StringComparison.OrdinalIgnoreCase));

    string? ExportDiagnostics(string? requestedFolder)
    {
        var folder = !string.IsNullOrWhiteSpace(requestedFolder)
            ? requestedFolder
            : host.PickFolder("Escolher onde salvar o diagnóstico");
        if (string.IsNullOrWhiteSpace(folder)) return null;
        trilogy ??= new Trilogy(projectRoot, LauncherPaths.DataDir);
        var one = trilogy.Inspect(Trilogy.First);
        var three = trilogy.Inspect(Trilogy.Third);
        var targets = new[]
        {
            new DiagnosticTarget("xc1", one.Folder, "xenoblade1.ini", "xenoblade1.log", one.Installed && Trilogy.InstalledOne(one.Folder)),
            new DiagnosticTarget("xc2", install.InstallDir, "xenoblade2.ini", "xenoblade2.log", install.IsReadyToPlay),
            new DiagnosticTarget("xc3", three.Folder, "xenoblade3.ini", "xenoblade3.log", three.Installed),
        };
        DiagnosticBundle.ExportToFolder(folder, hardware, LauncherUpdater.CurrentVersion, LauncherPaths.DataDir, targets);
        return "Diagnóstico salvo.";
    }

    void StartSetup(string id)
    {
        var maker=SetupFor(id); bool one=id==Trilogy.First;
        if(AnySetup || PreparingTitle!=null) throw new InvalidOperationException("Espere a operação atual terminar.");
        if(updateApplying || setupRunning || shaderRunning) throw new InvalidOperationException("Espere a operação atual terminar.");
        if(playing || GameRunner.IsGameRunning() || trilogy!.Inspect(id).Running) throw new InvalidOperationException("Feche o jogo primeiro.");
        var work=maker.RunAsync(()=>SendSetup(id));
        if(work.IsFaulted) work.GetAwaiter().GetResult();
        if(!one) { config.SetupThreeFile=SetupThree.FullFile; config.SetupThreeTarget=SetupThree.Target; config.Save(); }
        _ = Task.Run(async () =>
        {
            string? say=null; bool bad=false;
            try
            {
                string folder=await work;
                lock(libraryLock) trilogy!.Adopt(folder,id);
                if(!one) { config.SetupThreeFile=config.SetupThreeTarget=null; config.Save(); }
                say="Jogo instalado.";
                lock(libraryLock) try { Prepare(id,play:false); } catch(Exception ex) { LauncherLog.Write("effects after setup: "+ex.Message); }
            }
            catch(OperationCanceledException){say="Cancelado. O que já foi feito fica guardado.";}
            catch(Exception ex)
            {
                LauncherLog.Write("setup3: "+ex);
                bad=true; say=ex is IOException or UnauthorizedAccessException ? "Não foi possível gravar na pasta escolhida. Confira o espaço e a permissão." : ex.Message;
            }
            lock(libraryLock) try { SendCollection(say,bad); } catch(Exception ex) { LauncherLog.Write("setup3 end: "+ex.Message); }
            Housekeeping.Soon();
        });
    }

    void CollectionCommand(JsonNode request)
    {
        lock(libraryLock)
        {
            try
            {
                trilogy ??= new Trilogy(projectRoot,LauncherPaths.DataDir);
                string id=(string?)request["id"] ?? "";
                string? notice=null;
                string? action=(string?)request["action"];
                if(Host.ILauncherHost.PreviewMode && action is not ("refresh" or "music") && !QaSetup(request))
                {
                    // Permit a launch test only against the small, independent probe beside the QA profile.
                    var qa=Directory.GetParent(LauncherPaths.DataDir)?.FullName;
                    string probe=qa==null ? "" : Path.Combine(qa,"probe","Teste local","lab60");
                    if(id!=Trilogy.Third || action is not ("play" or "video") ||
                       !string.Equals(trilogy.Inspect(id).Folder,probe,StringComparison.OrdinalIgnoreCase) ||
                       !File.Exists(Path.Combine(probe,"runtime","test-probe.marker")) ||
                       !File.Exists(Path.Combine(probe,"runtime","xenoblade3.runtimeconfig.json")) ||
                       new FileInfo(Path.Combine(probe,"runtime",PlatformFiles.Three)).Length>=1024*1024)
                        throw new InvalidOperationException("Indisponível na prévia.");
                }
                switch(action)
                {
                    case "refresh": break;
                    case "setup": // the page was opened: an installation left in the middle comes back with its file and folder
                        if(id!=Trilogy.First && !SetupThree.Running && SetupThree.View().File==null && File.Exists(config.SetupThreeFile)) SetupThree.Check(config.SetupThreeFile!);
                        break;
                    case "setupPick":
                        if(host.PickFile(id==Trilogy.First ? "Escolher o arquivo do Xenoblade Chronicles (.nup)" : "Escolher o arquivo do Xenoblade Chronicles 3 (.nup)","Pacote NUP (*.nup)","*.nup") is {Length:>0} chosen) SetupFor(id).Check(chosen);
                        break;
                    case "setupFile":
                        SetupFor(id).Check((string?)request["path"] ?? "");
                        break;
                    case "setupTarget":
                        if(((string?)request["path"] ?? host.PickFolder("Escolher onde instalar")) is {Length:>0} place) SetupFor(id).SetTarget(place);
                        break;
                    case "setupStart":
                        StartSetup(id);
                        break;
                    case "setupCancel":
                        SetupFor(id).Cancel();
                        return; // what is running says when it stopped
                    case "dlss":
                        if(trilogy.Inspect(Trilogy.Third) is not {Installed:true, Running:false} here) throw new InvalidOperationException("Feche o jogo primeiro.");
                        FetchDlssThree(here.Folder);
                        break;
                    case "text":
                        trilogy.ChooseText((string?)request["value"] ?? "",Lang.GameLanguage(Lang.Current) ?? "1",id==Trilogy.First ? id : Trilogy.Third);
                        break;
                    case "battleVoice":
                        trilogy.ChooseBattleVoice((string?)request["value"] ?? "");
                        break;
                    case "muteUnfocused":
                        trilogy.ChooseMuteUnfocused((string?)request["value"] ?? "", id==Trilogy.First ? id : Trilogy.Third);
                        break;
                    case "chainAttackMusic":
                        trilogy.ChooseChainAttackMusic((string?)request["value"] ?? "");
                        break;
                    case "controllerPrompts":
                        trilogy.ChooseControllerPrompts((string?)request["value"] ?? "", id==Trilogy.First ? id : Trilogy.Third);
                        break;
                    case "diagZip":
                        notice=ExportDiagnostics((string?)request["path"]);
                        break;
                    case "importSave":
                        bool first=id==Trilogy.First;
                        if(trilogy.Inspect(first ? id : Trilogy.Third) is not {Installed:true, Running:false} into || first && into.Controls==null) throw new InvalidOperationException("Feche o jogo primeiro.");
                        if(((string?)request["path"] ?? host.PickFolder("Escolher a pasta dos saves")) is {Length:>0} savesFrom)
                            notice=ThreeSaves.Import(into.Folder,savesFrom,first)==1 ? "Save importado." : "Saves importados.";
                        break;
                    case "music": // one switch and one volume for the launcher, one piece for each title
                        if((string?)request["track"] is {} track) { if(id==Trilogy.First) config.MusicTrackOne=track; else config.MusicTrackThree=track; }
                        if((string?)request["level"] is "off" or "low" or "med" or "high") config.SoundLevel=(string)request["level"]!;
                        if((bool?)request["on"] is {} on)
                        {
                            config.MusicEnabled=on;
                            if(on && config.SoundLevel=="off") config.SoundLevel="low";
                        }
                        config.Save();
                        if(started!=0) PushState("config",config);
                        break;
                    case "locate":
                        var folder = id==Trilogy.First
                            ? (PlatformFiles.IsLinux ? host.PickFile("Escolher o programa do jogo","Programa","*") : host.PickFile("Escolher o programa do jogo","Programa (*.exe)","*.exe"))
                            : host.PickFolder("Escolher a pasta do Xenoblade Chronicles 3");
                        if(!string.IsNullOrWhiteSpace(folder))
                        {
                            trilogy.Locate(id,folder);
                            notice="Jogo localizado.";
                        }
                        break;
                    case "steamAdd":
                        notice=AddToSteam(id,request);
                        break;
                    case "steamRemove":
                        notice=RemoveFromSteam(id,(string?)request["user"]);
                        break;
                    case "shortcut":
                        SteamIntegration.CreateDesktopShortcut(Launcher,GameProgram(id),SteamIntegration.GameNames[id],"--play "+id);
                        notice="Atalho criado.";
                        break;
                    case "minimize":
                        trilogy.Minimize(id,(bool?)request["value"] ?? true);
                        break;
                    case "video" when id is Trilogy.Third or Trilogy.First:
                        trilogy.Apply(request["profile"]?.Deserialize<VideoProfile>(JsonOpts)
                            ?? throw new InvalidOperationException("Perfil inválido."), id);
                        notice="Configurações salvas.";
                        FetchFsr4(Path.Combine(trilogy.Inspect(id).Folder,"runtime"),trilogy.Inspect(id).Video?.Graphics?.GetValueOrDefault("upscale"));
                        break;
                    case "open":
                        var info=trilogy.Inspect(id);
                        if(!info.Installed)throw new InvalidOperationException("Localize o jogo primeiro.");
                        string path=info.Folder;
                        if ((string?)request["what"]=="saves")
                            path=Path.Combine(path,id==Trilogy.Third ? "xenoblade3_data" : "xenoblade1_data","save","user");
                        if (!Directory.Exists(path)) throw new IOException("Pasta indisponível.");
                        Process.Start(new ProcessStartInfo(path){UseShellExecute=true})?.Dispose();
                        break;
                    case "prepareSkip":
                        StopPreparing(skip:true);
                        return; // the game opens as soon as the work lets go
                    case "prepareStop":
                        StopPreparing(skip:false);
                        return;
                    case "play":
                        if(PreparingTitle is {} doing) { if(doing!=id) throw new InvalidOperationException("Espere a operação atual terminar."); Prepare(id,play:true); break; }
                        if(AnySetup) throw new InvalidOperationException("Espere a instalação terminar.");
                        if(updateApplying || setupRunning || shaderRunning || playing || GameRunner.IsGameRunning() ||
                           external is {HasExited:false} || trilogy.Inspect(Trilogy.Third).Running || trilogy.Inspect(Trilogy.First).Running)
                            throw new InvalidOperationException("Feche o jogo primeiro.");
                        if((bool?)request["now"]!=true && SetupFor(id).Refresh(trilogy.Inspect(id).Folder)) LauncherLog.Write("collection: engine brought up to date, "+id);
                        if((bool?)request["now"]!=true && Prepare(id,play:true)) break;
                        bool minimize=trilogy.Inspect(id).Minimize;
                        var process=trilogy.Start(id);
                        external=process;
                        host.Quiet(true);
                        if(minimize) host.Minimize();
                        _ = Task.Run(async () =>
                        {
                            await process.WaitForExitAsync();
                            lock(libraryLock)
                            {
                                if(external==process)
                                {
                                    external=null;
                                    host.Quiet(false);
                                    if(LeaveAfterGame()) return;
                                    if(minimize) host.Activate();
                                    SendCollection(process.ExitCode==0 ? null : "O jogo fechou com um erro.",process.ExitCode!=0);
                                }
                                process.Dispose();
                            }
                        });
                        break;
                    default: throw new InvalidOperationException("Ação indisponível.");
                }
                SendCollection(notice);
                if(action=="refresh") PlayFromOutside();
            }
            catch(Exception ex)
            {
                LauncherLog.Write("collection: "+ex.Message);
                try { if(trilogy!=null){ SendCollection(ex.Message,true);return; } }
                catch(Exception e){LauncherLog.Write("collection refresh: "+e.Message);}
                host.Post(JsonSerializer.Serialize(new {t="collection",notice=ex.Message,error=true},JsonOpts));
            }
        }
    }
}
