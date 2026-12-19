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
    static string Rel(string name)=>"translations/ko/display/"+name+".json";
    static void RestoreDisplay(bool local) {
        foreach(var name in Features) foreach(var slot in new[]{"active","previous"}) {
            try {
                var dir=local?LocalCdnDir:Resolve(name,slot);
                if(dir==null)continue;
                var hash=local?Manifest(File.ReadAllText(Path.Combine(dir,"manifest.json"))).GetValueOrDefault(Rel(name)):
                    Path.GetFileName(dir)[(name.Length+1)..];
                var path=Path.Combine(dir,Rel(name));
                if(!Verified(path,hash))continue;
                Display.Set(name,Display.Read(name,File.ReadAllBytes(path)));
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
    static async Task<string> StageDisplay(Dictionary<string,string> files,CancellationToken token) {
        var issue="";
        foreach(var name in Features) {
            if(!files.TryGetValue(Rel(name),out var hash))continue;
            try {
                if(!ValidHash(hash))throw new InvalidDataException();
                var dir=Path.Combine(Sets,name+"-"+hash);
                var path=Path.Combine(dir,Rel(name));
                if(Resolve(name,"active")==dir && Verified(path,hash))continue;
                var bytes=await Download(Rel(name),hash,token);
                var data=Display.Read(name,bytes);
                AtomicWriteBytes(path,bytes);
                Commit(name,dir);
                Display.Queue.Enqueue((name,data));
            }catch(Exception e){issue+=" "+name+":"+e.GetType().Name;}
        }
        return issue;
    }
}
internal static partial class Display
{
    internal static ConcurrentQueue<(string,JsonElement)> Queue=new();
    static JsonElement gacha,news,fortune;
    static HashSet<string> guarded=new();
    static void Info(string s)=>LilytransStore.Log?.Msg("[Display] "+s);
    static bool On(JsonElement d)=>d.ValueKind==JsonValueKind.Object && d.GetProperty("enabled").GetBoolean();
    internal static JsonElement Read(string name,byte[] bytes) {
        using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{AllowDuplicateProperties=false});
        var d=doc.RootElement;
        if(d.GetProperty("schema").GetInt32()!=1)throw new InvalidDataException();
        if(On(d))switch(name){
            case "fortune":
                if(d.GetProperty("pages").GetArrayLength()!=4)throw new InvalidDataException();
                foreach(var p in d.GetProperty("pages").EnumerateArray().Skip(1))
                    if(LilytransStore.Sha256BytesHex(p.GetProperty("png").GetBytesFromBase64())!=p.GetProperty("sha").GetString())throw new InvalidDataException();
                break;
            case "gacha":
                foreach(var t in d.GetProperty("plates").EnumerateObject()){
                    if(LilytransStore.Sha256BytesHex(t.Value.GetBytesFromBase64())!=t.Name)throw new InvalidDataException("plate");
                }
                foreach(var p in d.GetProperty("routes").EnumerateObject()) {
                    var r=p.Value;
                    if(p.Name.Length!=64||!r.GetProperty("url").GetString().StartsWith("https://lilyange.webaccel.saikyo.biz/img/mgacha/")||
                       r.GetProperty("id").GetInt32()<1 || r.GetProperty("labels").GetArrayLength()>12)throw new InvalidDataException();
                }
                break;
            case "news":
                foreach(string field in new[]{"ui","translations","articles","images"})
                    if(d.GetProperty(field).ValueKind!=JsonValueKind.Object)throw new InvalidDataException();
                break;
        }
        return d.Clone();
    }
    internal static void Set(string name,JsonElement data){
        if(name=="gacha"){
            ClearArt();DropTiles();gacha=data;
            guarded=On(data)?data.GetProperty("routes").EnumerateObject().Select(e=>e.Value.GetProperty("url").GetString()).ToHashSet():new();
        } else if(name=="news"){news=data;sendNews=true;}
        else if(name=="fortune"){UndoFortune();fortune=data;}
        Info(name+" enabled="+On(data));
    }
    internal static bool Guarded(string url)=>guarded.Count>0&&guarded.Contains(url.Split('?')[0]);
    internal static void Apply(HarmonyLib.Harmony h) {
        void Hook(Type owner,string method,string patch,bool prefix=false) {
            try {
                var m=new HarmonyMethod(typeof(Display),patch);
                h.Patch(AccessTools.Method(owner,method),prefix:prefix?m:null,postfix:prefix?null:m);
            }catch(Exception e){Info(method+" unavailable "+e.GetType().Name);}
        }
        Hook(typeof(GachaCanvasManager),"SetMainImage",nameof(View),true);
        Hook(typeof(GachaCanvasManager),"SetGachaView",nameof(View));
        Hook(typeof(GachaCanvasManager),"OnEnableProc",nameof(View));
        Hook(typeof(WebViewManager),"Open",nameof(Opening),true);
        Hook(typeof(WebViewManager),"Close",nameof(Closing),true);
        Hook(typeof(WebViewObject),"LoadURL",nameof(Loading),true);
        Hook(typeof(WebViewObject),"CallOnStarted",nameof(Started),true);
        Hook(typeof(WebViewObject),"CallOnLoaded",nameof(Loaded));
        Hook(typeof(LoginBonusManager),"LoginBonusPlay",nameof(Bonus),true);
    }
    static HashSet<string> errors=new();
    static void Fail(string id,Exception e){if(errors.Add(id))Info(id+" "+e.GetType().Name+" "+e.Message.Split('\n')[0].Substring(0,Math.Min(e.Message.Split('\n')[0].Length,100)));}
    internal static void Tick(){
        try{while(Queue.TryDequeue(out var pair))Set(pair.Item1,pair.Item2);}catch(Exception e){Fail("switch",e);}
        try{if(manager!=null||observed!=null||art!=null)Draw();}catch(Exception e){Fail("art",e);ClearArt();manager=null;observed=null;}
        try{if(CaptureGpu)ProbeCache();}catch(Exception e){Fail("GPU capture",e);}
        try{if(window!=null)Pump();}catch(Exception e){Fail("notice",e);Closing();}
        try{if(bonus!=null||applied!=null)CheckBonus();}catch(Exception e){Fail("fortune",e);UndoFortune();bonus=null;}
    }
}
