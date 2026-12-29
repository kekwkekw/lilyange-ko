using System.Text.Json;
using System.Collections.Concurrent;
using HarmonyLib;
using UnityEngine;
using Il2Cpp;
using Object=UnityEngine.Object;

namespace LilyMod;

public static partial class LilytransStore
{
    static readonly string[] Features={"gacha","news","fortune"};
    static readonly Dictionary<string,(string dir,JsonElement data)> DisplayRoots=new();
    static string Rel(string name)=>"translations/ko/display/"+name+".json";
    // A normal backup is allowed to repair damage, but never to undo a withdrawal.
    // The marker's presence is authoritative even if its payload is truncated.
    static bool Withdrawn(string name) {
        try { _=File.GetAttributes(Pointer(name,"withdrawn"));return true; }
        catch(FileNotFoundException){return false;}
        catch(DirectoryNotFoundException){return false;}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return true;}
    }
    static bool EnabledDisplay(JsonElement data)=>data.ValueKind==JsonValueKind.Object && data.GetProperty("enabled").GetBoolean();
    static void MarkWithdrawn(string name,string hash) =>
        AtomicWriteBytes(Pointer(name,"withdrawn"),System.Text.Encoding.ASCII.GetBytes(hash));
    static void CommitDisplay(string name,string dir,string hash,JsonElement data,(string dir,JsonElement data) loaded) {
        if(EnabledDisplay(data)) {
            Commit(name,dir,loaded.dir);
            // Only a verified approval from the current manifest may lift the block.
            // A crash before this last operation leaves the feature off.
            if(Withdrawn(name))File.Delete(Pointer(name,"withdrawn"));
            return;
        }
        // Disable before switching either pointer. A failed pointer commit is retried.
        if(!Withdrawn(name))MarkWithdrawn(name,hash);
        if(EnabledDisplay(loaded.data)) {
            // Older readers do not know about the marker; don't leave a live backup.
            AtomicWriteBytes(Pointer(name,"previous"),System.Text.Encoding.ASCII.GetBytes(hash));
            Commit(name,dir);
        } else Commit(name,dir,loaded.dir);
    }
    static void RestoreDisplay(bool local) {
        DisplayRoots.Clear();
        foreach(var name in Features) foreach(var slot in new[]{"active","previous"}) {
            try {
                var dir=local?LocalCdnDir:Resolve(name,slot);
                if(dir==null)continue;
                var hash=local?Manifest(File.ReadAllText(Path.Combine(dir,"manifest.json"))).GetValueOrDefault(Rel(name)):
                    Path.GetFileName(dir)[(name.Length+1)..];
                var path=Path.Combine(dir,Rel(name));
                var bytes=ReadVerified(path,hash);
                if(bytes==null)continue;
                var data=Display.Read(name,bytes);
                if(name=="gacha" && EnabledDisplay(data) && data.GetProperty("plates").EnumerateObject()
                    .Any(p=>!HasValidObjectMeta(GachaPlateFile(p.Name),Display.PlateSpec(p))))continue;
                if(!local) {
                    var blocked=Withdrawn(name);
                    if(blocked && EnabledDisplay(data))continue;
                    if(!blocked && !EnabledDisplay(data)) {
                        // Migrate a pre-marker cache without reviving earlier enabled content
                        // on a read-only disk. Staging will retry the missing write.
                        try {MarkWithdrawn(name,hash);}
                        catch(Exception e){Log?.Warning("[Display] withdrawal "+name+" "+e.GetType().Name);}
                    }
                }
                Display.Set(name,data);
                DisplayRoots[name]=(dir,data);
                break;
            }catch(Exception ex){Log?.Warning("[Display] restore "+name+" "+ex.GetType().Name);}
            if(local)break;
        }
    }
    private static string previewHash;
    internal static void PreviewRefresh(){
        if(CoreRoot!=LocalCdnDir||!Config.EnableDebugLog)return;
        var file=Path.Combine(LocalCdnDir,"manifest.json");
        var next=Sha256FileHex(file);
        if(previewHash!=null&&previewHash!=next)RestoreDisplay(true);
        previewHash=next;
    }
    static async Task<bool> StagePlates(JsonElement data,bool active,bool forceVerify,CancellationToken token) {
        bool repaired=false;
        var verified=new Dictionary<string,FileStamp>();
        foreach(var plate in data.GetProperty("plates").EnumerateObject()) {
            token.ThrowIfCancellationRequested();
            var sha=plate.Name;
            var spec=Display.PlateSpec(plate);
            var target=Png(sha);
            if(active && !forceVerify && plateStamps.TryGetValue(sha,out var stamp) &&
                File.Exists(target) && ImageStamp(target)==stamp) {
                verified.Add(sha,stamp);
                continue;
            }
            if(!VerifiedImage(target,sha,spec,out stamp,forceVerify:forceVerify)) {
                var bytes=await Download("translations/ko/display/gacha/plates/"+sha+".png",sha,token);
                CheckPng(bytes,spec);
                token.ThrowIfCancellationRequested();
                AtomicWriteBytes(target,bytes);
                if(!VerifiedImage(target,sha,spec,out stamp,fresh:true))throw new InvalidDataException("staged plate");
                repaired=true;
            }
            verified.Add(sha,stamp);
        }
        plateStamps=verified;
        return repaired;
    }
    static async Task<string> StageDisplay(Dictionary<string,string> files,CancellationToken token,Action<Exception> recordFailure) {
        var issue="";
        foreach(var name in Features) {
            token.ThrowIfCancellationRequested();
            if(!files.TryGetValue(Rel(name),out var hash))continue;
            try {
                if(!ValidHash(hash))throw new InvalidDataException();
                var dir=Path.Combine(Sets,name+"-"+hash);
                var path=Path.Combine(dir,Rel(name));
                var loaded=DisplayRoots.GetValueOrDefault(name);
                var cached=ReadVerified(path,hash);
                bool active=loaded.dir==dir && Resolve(name,"active")==dir && cached!=null &&
                    Withdrawn(name)!=EnabledDisplay(loaded.data);
                var bytes=cached??await Download(Rel(name),hash,token);
                var data=active?loaded.data:Display.Read(name,bytes);
                bool plates=name=="gacha" && EnabledDisplay(data);
                var seen=plateDamage.Snapshot();
                bool repaired=plates && await StagePlates(data,active,plateDamage.Pending(seen),token);
                token.ThrowIfCancellationRequested();
                if(active && !repaired) {
                    if(plates)plateDamage.Complete(seen);
                    continue;
                }
                if(cached==null)AtomicWriteBytes(path,bytes);
                var change=new MainSwitch(token);
                Display.Queue.Enqueue(()=>{
                    if(!change.TryClaim())return;
                    try {
                        token.ThrowIfCancellationRequested();
                        if(!Verified(path,hash))throw new InvalidDataException("staged display changed");
                        Display.Set(name,data);
                        token.ThrowIfCancellationRequested();
                        CommitDisplay(name,dir,hash,data,loaded);
                        DisplayRoots[name]=(dir,data);
                        change.Success();
                    } catch(Exception fault) {
                        bool blocked=EnabledDisplay(loaded.data)&&Withdrawn(name);
                        if(blocked)DisplayRoots.Remove(name);
                        try {Display.Set(name,blocked?default:loaded.data);}
                        catch(Exception ex){Log?.Warning("[Display] rollback "+name+" "+ex.GetType().Name);}
                        change.Fail(fault);
                    }
                });
                await change.WaitAsync().ConfigureAwait(false);
                if(plates)plateDamage.Complete(seen);
            }catch(Exception e) when(!token.IsCancellationRequested){recordFailure(e);issue+=" "+name+":"+e.GetType().Name;}
        }
        return issue;
    }
}
internal static partial class Display
{
    internal static readonly ConcurrentQueue<Action> Queue=new();
    static JsonElement gacha,news,fortune;
    static HashSet<string> guarded=new();
    static void Info(string s)=>LilytransStore.Log?.Msg("[Display] "+s);
    static bool On(JsonElement d)=>d.ValueKind==JsonValueKind.Object && d.GetProperty("enabled").GetBoolean();
    static bool Digest(string h)=>h?.Length==64&&h.All(Uri.IsHexDigit);
    static (int,int) Picture(JsonElement value,string expected){
        byte[] b=value.GetBytesFromBase64();
        if(LilytransStore.Sha256BytesHex(b)!=expected)throw new InvalidDataException("display PNG digest");
        return LilytransStore.PngSize(b);
    }
    static bool Dimensions(JsonElement r,int w,int h){
        var s=r.GetProperty("size");
        return s.GetArrayLength()==2&&s[0].GetInt32()==w&&s[1].GetInt32()==h;
    }
    internal static (int w,int h,int size) PlateSpec(JsonProperty plate) {
        var value=plate.Value;
        int w=value.GetProperty("width").GetInt32(),h=value.GetProperty("height").GetInt32();
        int size=value.GetProperty("bytes").GetInt32();
        if(!Digest(plate.Name) || value.GetProperty("file").GetString()!="display/gacha/plates/"+plate.Name+".png" ||
            w is <1 or >16384 || h is <1 or >16384 || size is <57 or >=33554432)
            throw new InvalidDataException("gacha plate metadata");
        return (w,h,size);
    }
    internal static JsonElement Read(string name,byte[] bytes) {
        try {return ParseDisplay(name,bytes);}
        catch(Exception e) when(e is KeyNotFoundException or InvalidOperationException or FormatException) {
            throw new InvalidDataException("display fields",e);
        }
    }
    static string RequiredString(JsonElement value) =>
        value.ValueKind==JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString() : throw new InvalidDataException("display string");
    private static JsonElement ParseDisplay(string name,byte[] bytes) {
        using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{AllowDuplicateProperties=false});
        var d=doc.RootElement;
        LilytransStore.RequireSchema(d,name=="gacha"?2:1);
        if(On(d))switch(name){
            case "fortune":
                var meta=d.GetProperty("pages");
                if(meta.GetArrayLength()!=4||!Digest(d.GetProperty("atlas").GetString())||
                   string.IsNullOrWhiteSpace(d.GetProperty("version").GetString())||
                   d.GetProperty("path").GetString()!="LoginBonusWindow/logbo_omikuji/animation/SD")
                    throw new InvalidDataException("fortune atlas");
                for(int i=0;i<4;i++){
                    var p=meta[i];
                    if(string.IsNullOrWhiteSpace(p.GetProperty("material").GetString())||
                       string.IsNullOrWhiteSpace(p.GetProperty("texture").GetString())||!Dimensions(p,1024,1024)||
                       i>0&&Picture(p.GetProperty("png"),p.GetProperty("sha").GetString())!=(1024,1024))
                        throw new InvalidDataException("fortune page");
                }
                break;
            case "gacha":
                var plates=new Dictionary<string,(int,int)>();
                foreach(var t in d.GetProperty("plates").EnumerateObject()){
                    var spec=PlateSpec(t);
                    plates.Add(t.Name,(spec.w,spec.h));
                }
                var referenced=new HashSet<string>();
                foreach(var p in d.GetProperty("routes").EnumerateObject()) {
                    var r=p.Value;
                    if(!Digest(p.Name)||!System.Text.RegularExpressions.Regex.IsMatch(RequiredString(r.GetProperty("url")),
                        @"\Ahttps://lilyange\.webaccel\.saikyo\.biz/img/mgacha/[0-9]{1,10}/gacha_img(?:_[0-9]{1,3})?\z")||
                       r.GetProperty("id").GetInt32()<1||!Dimensions(r,2000,720)||r.GetProperty("labels").GetArrayLength()>12||
                       r.TryGetProperty("replacement",out var rep)&&!Digest(rep.GetString())||
                       r.TryGetProperty("observedGpu",out var gpu)&&(!Digest(gpu.GetString())||!Digest(r.GetProperty("sourcePng").GetString())||
                           !System.Text.RegularExpressions.Regex.IsMatch(RequiredString(r.GetProperty("revision")),@"\A[0-9]{8,14}\z")))
                        throw new InvalidDataException("gacha route");
                    _=r.GetProperty("sub").GetBoolean();
                    foreach(var label in r.GetProperty("labels").EnumerateArray()){
                        if(label.ValueKind!=JsonValueKind.Array||label.GetArrayLength()<8)
                            throw new InvalidDataException("short gacha label");
                        string key=RequiredString(label[7]);
                        int x=label[0].GetInt32(),y=label[1].GetInt32(),w=label[2].GetInt32(),h=label[3].GetInt32();
                        if(x<0||y<0||w<=0||h<=0||x>2000-w||y>720-h||
                           !plates.TryGetValue(key,out var size)||size!=(2*w,2*h))
                            throw new InvalidDataException("gacha plate placement");
                        referenced.Add(key);
                    }
                }
                if(referenced.Count!=plates.Count)throw new InvalidDataException("orphan gacha plate");
                break;
            case "news":
                foreach(string field in new[]{"ui","translations"})
                    foreach(var t in d.GetProperty(field).EnumerateObject())
                        if(t.Value.ValueKind!=JsonValueKind.String)throw new InvalidDataException("notice text");
                var categories=d.GetProperty("categories");
                if(categories.GetArrayLength() is <1 or >11||categories.EnumerateArray().Any(c=>c.ValueKind!=JsonValueKind.String))
                    throw new InvalidDataException("notice categories");
                foreach(var item in d.GetProperty("articles").EnumerateObject())
                    if(string.IsNullOrWhiteSpace(item.Value.GetProperty("title").GetString())||
                       item.Value.GetProperty("sequence").EnumerateArray().Any(t=>t.ValueKind!=JsonValueKind.String))
                        throw new InvalidDataException("notice sequence");
                foreach(var item in d.GetProperty("images").EnumerateObject()){
                    var sha=item.Value.GetProperty("sha").GetString();
                    if(!item.Name.StartsWith("https://lilyange.webaccel.saikyo.biz/img/news/",StringComparison.Ordinal)||
                       item.Value.GetProperty("caption").ValueKind!=JsonValueKind.String||sha!=""&&!Digest(sha))
                        throw new InvalidDataException("notice image");
                }
                break;
        }
        return d.Clone();
    }
    internal static void Set(string name,JsonElement data){
        if(name=="gacha"){
            ClearArt();DropTiles();plateDecoder.Reset();gacha=data;
            guarded=On(data)?data.GetProperty("routes").EnumerateObject().Select(e=>e.Value.GetProperty("url").GetString()).ToHashSet():new();
        } else if(name=="news"){news=data;sendNews=true;}
        else if(name=="fortune"){UndoFortune();fortune=data;}
        Info(name+" enabled="+On(data));
    }
    internal static bool Guarded(string url)=>guarded.Count>0&&guarded.Contains(url.Split('?')[0]);
    static void Hook(HarmonyLib.Harmony h,Type owner,string method,string patch,bool prefix=false) {
        try {
            var m=new HarmonyMethod(typeof(Display),patch);
            h.Patch(AccessTools.Method(owner,method),prefix:prefix?m:null,postfix:prefix?null:m);
        }catch(Exception e){RuntimeModules.Miss(method,e);Info(method+" unavailable "+e.GetType().Name);}
    }
    internal static void ApplyGacha(HarmonyLib.Harmony h) {
        Hook(h,typeof(GachaCanvasManager),"SetMainImage",nameof(View),true);
        Hook(h,typeof(GachaCanvasManager),"SetGachaView",nameof(View));
        Hook(h,typeof(GachaCanvasManager),"OnEnableProc",nameof(View));
    }
    internal static void ApplyNews(HarmonyLib.Harmony h) {
        Hook(h,typeof(WebViewManager),"Open",nameof(Opening),true);
        Hook(h,typeof(WebViewManager),"Close",nameof(Closing),true);
        Hook(h,typeof(WebViewObject),"LoadURL",nameof(Loading),true);
        Hook(h,typeof(WebViewObject),"CallOnStarted",nameof(Started),true);
        Hook(h,typeof(WebViewObject),"CallOnLoaded",nameof(Loaded));
    }
    internal static void ApplyFortune(HarmonyLib.Harmony h) {
        Hook(h,typeof(LoginBonusManager),"LoginBonusPlay",nameof(Bonus),true);
    }
    static HashSet<string> errors=new();
    static void Fail(string id,Exception e){if(errors.Add(id))Info(id+" "+e.GetType().Name+" "+e.Message.Split('\n')[0].Substring(0,Math.Min(e.Message.Split('\n')[0].Length,100)));}
    static bool? lastKorean;
    static bool? lastOriginal;
    static bool? lastUi;
    internal static void ImagesChanged(){
        // The display metadata and its images have independent commit points.
        ClearArt();
        sendNews=true;
    }
    internal static void Tick(){
        bool enabled=ImagePatch.Korean;
        bool originalMode=LilytransStore.OriginalUi;
        bool ui=LilytransStore.Config.EnableUiTranslation;
        if(lastUi!=ui){lastUi=ui;sendNews=true;}
        if(lastKorean!=enabled || lastOriginal!=originalMode) {
            bool refresh=lastKorean.HasValue;
            lastKorean=enabled;lastOriginal=originalMode;
            if(refresh) {
                ClearArt();DropTiles();UndoFortune();
                sendNews=true;
                ImagePatch.RefreshActiveImages();
            }
        }
        try{while(Queue.TryDequeue(out var apply))apply();}catch(Exception e){Fail("switch",e);}
        try{if(manager!=null||observed!=null||art!=null||tiles.Count!=0||fingerprints.Count!=0)Draw();}catch(Exception e){Fail("art",e);ClearArt();manager=null;observed=null;}
        try{if(CaptureGpu)ProbeCache();}catch(Exception e){Fail("GPU capture",e);}
        try{if(window!=null)Pump();}catch(Exception e){Fail("notice",e);Closing();}
        try{if(bonus!=null||applied!=null)CheckBonus();}catch(Exception e){Fail("fortune",e);UndoFortune();bonus=null;}
    }
}
