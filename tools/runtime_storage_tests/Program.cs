using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Collections.Concurrent;
using System.Net;
using static LilyMod.FakeHttp;
using static MelonLoader.Utils.MelonEnvironment;

namespace MelonLoader {
 public class MelonLogger {
  public class Instance {
   public void Msg(string s){}
   public void Warning(string s){}
   public void Error(string s)=>Console.Error.WriteLine(s);
  }
 }
}
namespace MelonLoader.Utils {
 public static class MelonEnvironment {public static string UserDataDirectory;}
}

namespace LilyMod {
 internal static class NativeUiPatch {
  internal static string Last;
  internal static void SyncState(string state)=>Last=state;
 }
 internal static class LilyModCore { internal const string ModVersion="mock"; internal static MelonLoader.MelonLogger.Instance Log=>LilytransStore.Log; }
 internal static partial class Display {
  internal static readonly Dictionary<string,JsonElement> Visible=new();
  internal static string Fault;
  internal static void Set(string name,JsonElement d){
   if(name==Fault){Fault=null;throw new InvalidOperationException("main display fault");}
   Visible[name]=d;
   DuringSet?.Invoke(name);
  }
  static void ClearArt(){}
  internal static void ImagesChanged(){}
  static void DropTiles(){}
  static void UndoFortune(){}
 }

 internal class FakeHttp : HttpMessageHandler {
  internal static DateTime Now=DateTime.UtcNow;
  internal static ConcurrentDictionary<string,byte[]> Source=new();
  internal static int Requests,Delays,PngChecks;
  internal static Action<string> BeforeWrite,BeforeMove;
  internal static TaskCompletionSource Pause;
  internal static Action DuringRefresh;
  internal static Action<string> VerifiedAsset,DuringSet;
  internal static Func<string,Task> Response;
  internal static void Refresh()=>DuringRefresh?.Invoke();
  internal static Task Delay(TimeSpan time,CancellationToken token){
   if(time!=TimeSpan.FromSeconds(30))throw new Exception("unexpected delay");
   Interlocked.Increment(ref Delays);return Task.CompletedTask;
  }
  protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token){
   if(req.RequestUri.Host!="mock.invalid")throw new Exception("mock source only");
   string key=req.RequestUri.AbsolutePath.TrimStart('/');
   if(key=="manifest.json")Interlocked.Increment(ref Requests);
   var p=Pause;if(p!=null)await p.Task.WaitAsync(token);
   if(Response!=null)await Response(key);
   if(!Source.TryGetValue(key,out byte[] bytes))return new(HttpStatusCode.NotFound);
   return new(HttpStatusCode.OK){Content=new ByteArrayContent(bytes)};
  }
 }

 public static partial class LilytransStore {
  static List<object> cases=new();static int failures;
  static void Check(string name,bool pass,string detail=""){
   cases.Add(new{name,pass,detail});
   if(!pass){failures++;Console.WriteLine("FAIL "+name+" "+detail);}
  }
  static string NewPath(string label)=>Path.GetFullPath("tmp/"+label);
  static void Start(string label){
   UserDataDirectory=NewPath(label);Directory.CreateDirectory(CacheDir);
   Config=new(){CdnBaseUrl="https://mock.invalid",AllowCustomCdnUrl=true};
   BeforeWrite=BeforeMove=null;Source.Clear();Pause=null;
   ColdState();
  }
  static void ColdState(){
   ImageCorrupted=false;plateStamps.Clear();DisplayRoots.Clear();
   ImageRoot=null;CoreRoot=null;CoreReady=false;PendingImageReload=false;lastGood="";
   Display.Queue.Clear();Display.Visible.Clear();ImagePatch.Reset();NativeUiPatch.Last="";
  }
  static string StatusName(string name)=>name=="core"?CoreRoot:name=="images"?ImageRoot:Display.Visible.GetValueOrDefault(name).ValueKind==JsonValueKind.Object?Display.Visible[name].GetProperty("test").GetString():null;
  static string[] kinds={"core","images","news","gacha","fortune"};
  static byte[] Png1=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
  static string ImageRel="translations/ko/images/test.png";
  static string FontRel="fonts/NotoSansKR-Regular.ttf";
  static string UiRel="translations/ko/ui.json";
  static string Sha(byte[] b)=>Sha256BytesHex(b);
  static void Modify(string path,byte[] bytes){
   Source[path]=bytes;
   var m=JsonNode.Parse(Source["manifest.json"]);m["files"][path]=Sha(bytes);
   Source["manifest.json"]=Encoding.UTF8.GetBytes(m.ToJsonString());
  }
  static void Host(string rev,byte[] png=null,int width=1){
   Source.Clear();
   Source[UiRel]=JsonSerializer.SerializeToUtf8Bytes(new{key=rev});
   Source[CoreFiles[1]]="{\"name\":\"A\"}"u8.ToArray();
   Source[CoreFiles[2]]="{\"/a\":{\"x\":{\"y\":\"z\"}}}"u8.ToArray();
   Source[CoreFiles[3]]="[{\"endpoint\":\"/a\",\"paths\":[\"a\"],\"source_regex\":\"x\",\"ko_format\":\"y\"}]"u8.ToArray();
   Source[CoreFiles[4]]=JsonSerializer.SerializeToUtf8Bytes(new{TEST=new{path="translations/ko/scenarios/foo.json",sha256=new string('a',64)}});
   Source[FontRel]=ReadSeed(FontRel)??new byte[]{0,1,0,0,0,0,0,0};
   foreach(var f in Features)
    Source[Rel(f)]=JsonSerializer.SerializeToUtf8Bytes(new{schema=f=="gacha"?2:1,test=rev,enabled=false});
   Source[ImageRel]=png??Png1;
   Source[Catalog]=JsonSerializer.SerializeToUtf8Bytes(new{schema=1,images=new[]{new{kind="sprite",name=rev,width,height=1,file="images/test.png",sha256=Sha(Source[ImageRel]),bytes=Source[ImageRel].Length}}});
   Source["manifest.json"]=JsonSerializer.SerializeToUtf8Bytes(new{schema=1,game="lilyange",files=Source.ToDictionary(e=>e.Key,e=>Sha(e.Value))});
  }
  static CancellationTokenSource InFlight;
  static async Task<bool> Sync(Action late=null,Action onDisplay=null){
   using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
   using var cts=CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
   InFlight=cts;
   var task=SyncFromCdnAsync(cts.Token);bool once=false;
   while(!task.IsCompleted || PendingImageReload || !Display.Queue.IsEmpty){
    if(PendingImageReload && !once){late?.Invoke();once=true;}
    if(!Display.Queue.IsEmpty&&onDisplay!=null){onDisplay();onDisplay=null;}
    MainStep();try{Display.Tick();}catch(InvalidOperationException ex) when(ex.Message=="main display fault"){}
    await Task.Delay(2,deadline.Token);
   }
   return await task;
  }
  static void Corrupt(){
   foreach(var k in kinds){
    string name=k=="core"?UiRel:k=="images"?Catalog:Rel(k);
    File.WriteAllText(Path.Combine(Resolve(k,"active"),name),"{}");
   }
  }
  static async Task Generations(){
   Start("rollback");Host("A");Check("activate-A",await Sync());
   var A=kinds.ToDictionary(k=>k,StatusName);
   Host("B");Check("activate-B",await Sync());
   Corrupt();ColdState();Restore();
   foreach(var k in kinds)Check("first-recovery-"+k,A[k]!=null&&StatusName(k)==A[k]);
   Host("C");Check("activate-C",await Sync());
   Corrupt();ColdState();Restore();
   foreach(var k in kinds)Check("second-recovery-"+k,A[k]!=null&&StatusName(k)==A[k]);
   Host("C");Check("repair-C",await Sync()&&_ui["key"]=="C"&&Features.All(k=>StatusName(k)=="C"));
  }
  static async Task Startup(){
   Start("offline");Restore();
   Check("offline-core",CoreReady && _ui.Count>0 && _scenarioIndex.Count>0);
   Check("offline-font-present",File.Exists(FontFilePath));
   Check("offline-committed",Resolve("core","active")==CoreRoot);
   Check("offline-no-images",ImageRoot==null);
   Start("badfont");AtomicWriteBytes(Path.Combine(CacheDir,FontRel),"bad"u8.ToArray());Restore();
   Check("offline-font-replaces-broken-old",File.Exists(FontFilePath)&&File.ReadAllBytes(FontFilePath).Length>1024);
   Host("A");Check("after-reconnect",await Sync()&&_ui["key"]=="A");
   Start("local");Host("LOCAL");
   foreach(var p in Source)AtomicWriteBytes(Path.Combine(LocalCdnDir,p.Key),p.Value);
   void Preview(bool use){
    File.WriteAllBytes(Path.Combine(RootDir,"config.json"),JsonSerializer.SerializeToUtf8Bytes(new{UseLocalCdn=use,CdnBaseUrl="https://mock.invalid",AllowCustomCdnUrl=true,EnableDebugLog=true,EnableAuthCapture=true,CaptureUntilUtc="2000-01-01T00:00:00Z"}));
    LoadOrCreateConfig();
   }
   Preview(false);Restore();
   Check("legacy-preview-ignored",Online&&CoreRoot!=LocalCdnDir&&!Config.EnableAuthCapture);
   Preview(true);ColdState();Requests=0;Restore();TickSync();await Task.Delay(30);
   Check("intentional-local-overrides",!Online&&CoreRoot==LocalCdnDir&&Requests==0&&NativeUiPatch.Last=="local");
   Preview(false);
   ColdState();Restore();Host("NORMAL");Check("restore-remote",Online&&await Sync()&&_ui["key"]=="NORMAL");
   Start("legacy-cache");Host("OLD");
   foreach(var p in Source)AtomicWriteBytes(Path.Combine(CacheDir,p.Key),p.Value);
   Restore();Check("legacy-cache-offline",CoreRoot==CacheDir&&ImageRoot==CacheDir&&_ui["key"]=="OLD");
   Check("legacy-cache-migrates",await Sync()&&CoreRoot!=CacheDir&&ImageRoot!=CacheDir&&_ui["key"]=="OLD");
  }
  static async Task Damage(){
   Start("write");Host("A");Check("initial-write-base",await Sync());
   var A=CoreRoot;var img=ImageRoot;
   Host("B");BeforeWrite=p=>{if(p.EndsWith("core.active"))throw new IOException("full");};
   Check("write-interrupted",!await Sync()&&Resolve("core","active")==A&&CoreRoot==A&&_ui["key"]=="A"&&StatusName("news")=="B");
   BeforeWrite=null;ColdState();Restore();Check("cold-after-interrupt",CoreRoot==A);
   Check("retry-write",await Sync()&&_ui["key"]=="B");
   Host("C");Source[UiRel]="truncated"u8.ToArray();
   Check("hash-mismatch",!await Sync()&&_ui["key"]=="B"&&StatusName("news")=="C");
   Host("C");Modify(UiRel,"[]"u8.ToArray());Check("wrong-json-shape",!await Sync()&&_ui["key"]=="B");
   Host("D");Modify(Rel("news"),"{\"schema\":1,\"enabled\":true}"u8.ToArray());
   Check("isolated-display-error",!await Sync()&&_ui["key"]=="D"&&StatusName("news")=="C"&&StatusName("gacha")=="D");
   Host("E");Modify(Rel("fortune"),"{\"schema\":1,\"enabled\":true,\"pages\":[]}"u8.ToArray());
   Check("bad-fortune-structure",!await Sync()&&StatusName("fortune")=="D");
   Host("F");Modify(FontRel,new byte[]{1,2,3,4});
   Check("font-invalid-shape",!await Sync()&&_ui["key"]=="E");
   Host("G");Check("recover-after-errors",await Sync()&&_ui["key"]=="G");
   Start("image-invalid");Host("A");await Sync();img=ImageRoot;
   Host("B",width:2);Check("wrong-dimensions-same-payload",!await Sync()&&ImageRoot==img);
   Host("C",Png1[..25]);Check("truncated-png-valid-hash",!await Sync()&&ImageRoot==img);
   Host("D");Check("retry-after-invalid",await Sync()&&ImagePatch.Loaded==Sha(Source[Catalog]));
   Start("swap");Host("A");await Sync();img=ImageRoot;
   Host("B");bool injected=false;
   bool status=await Sync(()=>{injected=true;File.Delete(Png(Sha(Png1)));});
   Check("main-failure-no-current",injected&&!status&&NativeUiPatch.Last!="current");
   Check("main-failure-keep-active",injected&&ImageRoot==img&&Resolve("images","active")==img);
   Check("main-failure-retry",await Sync()&&ImagePatch.Loaded==Sha(Source[Catalog]));
   Host("C");var cur=ImageRoot;var bad=Source[Catalog];
   status=await Sync(()=>{var target=Path.Combine(Sets,"images-"+Sha(bad),Catalog);File.WriteAllText(target,"{}");});
   Check("main-catalog-changed",!status&&ImageRoot==cur&&Resolve("images","active")==cur);
   Check("retry-catalog",await Sync()&&ImagePatch.Loaded==Sha(Source[Catalog]));
   Start("boot");Host("A");await Sync();
   File.WriteAllText(Png(Sha(Png1)),"bad");ColdState();Restore();
   Check("corrupt-object-startup",ImageRoot==null);
   Check("retry-bad-object",await Sync()&&ImageRoot!=null);
  }
  static async Task Interruptions(){
   Start("initial-image-write");Host("A");
   BeforeWrite=p=>{if(p.EndsWith("images.active"))throw new IOException("full");};
   Check("first-image-write",!await Sync()&&ImageRoot==null&&ImagePatch.Loaded==null&&Resolve("images","active")==null);
   BeforeWrite=null;Check("retry-first-image",await Sync()&&ImagePatch.Loaded==Sha(Source[Catalog]));
   string current=ImagePatch.Loaded;var A=kinds.ToDictionary(k=>k,StatusName);
   Host("B");BeforeMove=p=>{if(p.EndsWith(".active"))throw new IOException("move");};
   bool status=await Sync();
   Check("interrupt-at-pointers",!status&&kinds.All(k=>StatusName(k)==A[k])&&ImagePatch.Loaded==current);
   Check("staging-cleanup",!Directory.EnumerateFiles(Sets,"*.tmp",SearchOption.AllDirectories).Any());
   BeforeMove=null;ColdState();Restore();
   Check("boot-after-pointer-fault",kinds.All(k=>StatusName(k)==A[k]));
   Check("retry-after-pointer-fault",await Sync()&&_ui["key"]=="B"&&ImagePatch.Loaded==Sha(Source[Catalog]));
   Host("C");Display.Fault="news";
   Check("main-display-fault",!await Sync()&&StatusName("news")=="B"&&StatusName("fortune")=="C");
   Check("main-display-retry",await Sync()&&StatusName("news")=="C");
   Host("D");BeforeMove=p=>{if(p.EndsWith("ui.json"))throw new IOException("full");};
   Check("interrupt-content-write",!await Sync()&&_ui["key"]=="C");
   BeforeMove=null;
   Check("retry-content-write",await Sync()&&_ui["key"]=="D");
   Host("E");Source["manifest.json"]="{\"schema\":1,\"schema\":1}"u8.ToArray();
   Check("bad-manifest",!await Sync()&&_ui["key"]=="D");
   Host("E");Source.TryRemove(UiRel,out _);
   Check("missing-content",!await Sync()&&_ui["key"]=="D"&&StatusName("news")=="E");
   Host("E");Pause=new(TaskCreationOptions.RunContinuationsAsynchronously);
   using(var cts=new CancellationTokenSource()) {
     var blocked=SyncFromCdnAsync(cts.Token);cts.Cancel();
     Check("manifest-timeout",!await blocked.WaitAsync(TimeSpan.FromSeconds(2))&&_ui["key"]=="D");
   }
   Pause=null;Check("retry-after-timeout",await Sync()&&_ui["key"]=="E");
   Host("F");
   using(var cts=new CancellationTokenSource()) {
     var blocked=SyncFromCdnAsync(cts.Token);
     for(int i=0;i<200 && !PendingImageReload && !blocked.IsCompleted;i++){Display.Tick();await Task.Delay(3);}
     cts.Cancel();bool result=await blocked.WaitAsync(TimeSpan.FromSeconds(2));MainStep();
     Check("cancel-awaiting-images",!result&&ImagePatch.Loaded!=Sha(Source[Catalog]));
   }
   Check("retry-after-cancel",await Sync()&&ImagePatch.Loaded==Sha(Source[Catalog]));
   var bytes=(byte[])Png1.Clone();bytes[43]^=8;
   File.WriteAllBytes(Png(Sha(Png1)),bytes);ColdState();Restore();
   Check("same-size-boot-metadata",ImageRoot!=null && !ImageCorrupted);
   Check("same-size-corruption",ImagePatch.VerifiedPayload("sprite:F:1x1",Sha(Png1))==null && ImageCorrupted);
   Check("same-size-retry",await Sync()&&ImageRoot!=null&&Verified(Png(Sha(Png1)),Sha(Png1)));
   string obj=Png(Sha(Png1)),previous=ImageRoot;Host("G");
   bool pngFault=false;
   status=await Sync(()=>{pngFault=true;File.WriteAllBytes(obj,bytes);File.SetLastWriteTimeUtc(obj,DateTime.UtcNow.AddMinutes(-1));});
   Check("late-image-change",pngFault&&!status&&ImageRoot==previous&&Resolve("images","active")==previous);
   Check("late-image-retry",await Sync()&&ImagePatch.Loaded==Sha(Source[Catalog])&&Verified(obj,Sha(Png1)));
   Host("H");var route=Rel("gacha");var stage=Path.Combine(Sets,"gacha-"+Sha(Source[route]),route);
   bool lateChange=false;
   status=await Sync(null,()=>{lateChange=true;File.WriteAllText(stage,"{}");});
   Check("late-display-change",lateChange&&!status&&StatusName("gacha")=="G"&&StatusName("news")=="H");
   Check("late-display-retry",await Sync()&&StatusName("gacha")=="H");
  }
  static async Task Boundaries(){
   Start("timing");Host("A");await Sync();var old=ImageRoot;
   Host("B");
   var next="translations/ko/images/next.png";
   var png2=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+ip1sAAAAASUVORK5CYII=");
   Source[next]=png2;
   var table=JsonNode.Parse(Source[Catalog]);
   table["images"].AsArray().Add(new{kind="sprite",name="new",width=1,height=1,file="images/next.png",sha256=Sha(png2),bytes=png2.Length});
   Modify(Catalog,Encoding.UTF8.GetBytes(table.ToJsonString()));
   var a=Png(Sha(Png1));
   var read=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
   VerifiedAsset=p=>{if(p==a)read.TrySetResult();};
   bool injected=false;
   Response=async key=>{
    if(key!=next)return;
    await read.Task.WaitAsync(TimeSpan.FromSeconds(2));
    var broken=(byte[])Png1.Clone();broken[42]^=3;
    File.WriteAllBytes(a,broken);File.SetLastWriteTimeUtc(a,DateTime.UtcNow.AddMinutes(-10));
    injected=true;
   };
   var result=await Sync();VerifiedAsset=null;Response=null;
   Check("changed-A-during-B",injected&&!result&&ImageRoot==old&&Resolve("images","active")==old&&NativeUiPatch.Last!="current");
   Check("changed-A-repair",await Sync()&&ImagePatch.Loaded==Sha(Source[Catalog])&&Verified(a,Sha(Png1)));
   Host("C");old=ImageRoot;var previous=ImagePatch.Loaded;
   bool refresh=false;
   DuringRefresh=()=>{DuringRefresh=null;refresh=true;InFlight.Cancel();Thread.Sleep(20);};
   result=await Sync();
   Check("cancel-inside-refresh",refresh&&!result&&ImageRoot==old&&Resolve("images","active")==old&&ImagePatch.Loaded==previous);
   Check("cancel-refresh-retry",await Sync()&&ImagePatch.Loaded==Sha(Source[Catalog]));
   Host("D");var gacha=Resolve("gacha","active");bool set=false;
   DuringSet=name=>{if(name!="gacha")return;DuringSet=null;set=true;InFlight.Cancel();Thread.Sleep(20);};
   result=await Sync();
   Check("cancel-inside-Set",set&&!result&&Resolve("gacha","active")==gacha&&StatusName("gacha")=="C");
   Check("cancel-set-retry",await Sync()&&StatusName("gacha")=="D");
  }
  static async Task Withdraw(string root){
   Start("withdraw");Host("A");
   bool State(bool expected)=>Features.All(k=>Display.Visible.TryGetValue(k,out var data)&&data.GetProperty("enabled").GetBoolean()==expected);
   foreach(var name in Features){
    var bytes=File.ReadAllBytes(Path.Combine(root,Rel(name)));
    var feature=JsonNode.Parse(bytes);feature["enabled"]=true;
    Modify(Rel(name),Encoding.UTF8.GetBytes(feature.ToJsonString()));
   }
   void SupplyPlates(){
    foreach(var p in JsonNode.Parse(Source[Rel("gacha")])["plates"].AsObject()){
     string path="translations/ko/"+p.Value["file"].GetValue<string>();
     Source[path]=File.ReadAllBytes(Path.Combine(root,path));
    }
   }
   SupplyPlates();
   Check("enabled-features",await Sync()&&State(true));
   var enabled=Features.ToDictionary(k=>k,k=>Source[Rel(k)]);
   void Approve(){Host("A");foreach(var k in Features)Modify(Rel(k),enabled[k]);SupplyPlates();}
   bool Off(string k)=>!Display.Visible.TryGetValue(k,out var entry)||
       entry.ValueKind!=JsonValueKind.Object||!entry.GetProperty("enabled").GetBoolean();
   Host("B");var m=JsonNode.Parse(Source["manifest.json"]);
   foreach(var name in Features)m["files"].AsObject().Remove(Rel(name));
   Source["manifest.json"]=Encoding.UTF8.GetBytes(m.ToJsonString());
   Check("absence-retains-active",await Sync()&&State(true));
   ColdState();Restore();Check("absence-retains-after-restart",State(true));
   Host("C");
   Check("explicit-disable",await Sync()&&State(false));
   ColdState();Restore();Check("disabled-after-restart",State(false));
   // A prior installation may have left both an active pointer and a fallback.
   foreach(var k in Features){
    var disabled=Path.Combine(Resolve(k,"active"),Rel(k));
    File.WriteAllText(disabled,"{}");
    File.WriteAllText(Pointer(k,"previous"),Sha(enabled[k]));
   }
   ColdState();Restore();
   Check("withdraw-damaged-payload",Features.All(Off));
   Check("withdraw-repair",await Sync()&&State(false));
   foreach(var k in Features){
    File.WriteAllText(Pointer(k,"active"),Sha(enabled[k]));
    File.WriteAllText(Pointer(k,"previous"),Sha(enabled[k]));
    File.WriteAllBytes(Pointer(k,"withdrawn"),[]);
   }
   ColdState();Restore();
   Check("withdraw-wrong-active-and-fallback",Features.All(Off));
   Check("withdraw-wrong-pointer-repair",await Sync()&&State(false));
   Approve();
   Check("reauthorize-after-damaged-marker",await Sync()&&State(true));
   ColdState();Restore();
   Check("reauthorize-cold",State(true));
   Host("C");
   BeforeMove=p=>{if(p.EndsWith("fortune.active"))throw new IOException("pointer interrupted");};
   bool ok=await Sync();BeforeMove=null;
   Check("withdraw-interrupted-pointer",!ok&&Off("fortune"));
   ColdState();Restore();
   Check("withdraw-interrupted-restart",Features.All(Off));
   Check("withdraw-interrupted-retry",await Sync()&&State(false));
   // Emulate a stop after approval wrote the new pointer, before it lifted the marker.
   foreach(var k in Features)File.WriteAllText(Pointer(k,"active"),Sha(enabled[k]));
   ColdState();Restore();
   Check("reauthorize-interrupted-restart",Features.All(Off));
   Approve();
   Check("reauthorize-interrupted-retry",await Sync()&&State(true));
   Host("C");
   BeforeMove=p=>{if(p.EndsWith("fortune.withdrawn"))throw new IOException("marker write failed");};
   ok=await Sync();BeforeMove=null;
   Check("withdraw-marker-failure-not-current",!ok && !Off("fortune"));
   Check("withdraw-marker-retry",await Sync()&&State(false));
   foreach(var k in Features){
    var marker=Pointer(k,"withdrawn");
    if(File.Exists(marker))File.Delete(marker);
    File.WriteAllText(Pointer(k,"previous"),Sha(enabled[k]));
   }
   ColdState();Restore();
   Check("withdraw-migrate-legacy-disabled",State(false)&&Features.All(k=>File.Exists(Pointer(k,"withdrawn"))));
   foreach(var k in Features)File.WriteAllText(Pointer(k,"active"),"bad");
   ColdState();Restore();
   Check("withdraw-migrate-damaged-pointer",Features.All(Off));
   Check("withdraw-migrate-repair",await Sync()&&State(false));
   Approve();
   Check("reauthorize-after-migration",await Sync()&&State(true));
  }
  static void PrivacyAndConfig(){
   Start("privacy");
   Config.AllowCustomCdnUrl=false;
   Check("mock-host-pinned",!Online);
   Config.CdnBaseUrl="https://raw.githubusercontent.com/kekwkekw/lilyange-ko/main";
   Check("official-host",Online);
   Check("reject-host-and-path-lookalikes",!IsAllowedCdnUrl("https://raw.githubusercontent.com.example/kekwkekw/lilyange-ko",false)
    && !IsAllowedCdnUrl("https://raw.githubusercontent.com/kekwkekw/lilyange-ko-other",false));
   Check("custom-host-limits",IsAllowedCdnUrl("https://mock.invalid",true) &&
    new[]{"http://mock.invalid","https://mock.invalid:8443","https://user@mock.invalid","relative"}.All(u=>!IsAllowedCdnUrl(u,true)));
   LoadOrCreateConfig();
   var file=Path.Combine(RootDir,"config.json");
   Check("pin-default-persisted",!JsonNode.Parse(File.ReadAllBytes(file))["AllowCustomCdnUrl"].GetValue<bool>());
   var saved=DialogueOptions.From(Config);
   var edit=new DialogueEdit(file,Config);
   edit.Preview(saved with {DisplayLanguage="ja"},Config);
   _lastConfigWriteUtc=DateTime.MinValue;
   edit.Accept(Config,true,saved);
   Check("save-no-reload",edit.Closed && _lastConfigWriteUtc==File.GetLastWriteTimeUtc(file) && !TryReloadConfigIfChanged());
   foreach(var mode in new[]{"borad","",null,"strict"}){
    Config.CaptureMode=mode;
    Check("fail-closed-"+(mode??"null"),!AuthCapture.IsBroadMode());
   }
   Config.CaptureMode="BROAD";
   Config.CaptureUntilUtc=DateTime.UtcNow.AddMinutes(5);
   Check("explicit-broad",AuthCapture.IsBroadMode());
   JsonNode Capture(string ep,string raw){
    AuthCapture.ProcessAndWrite("/"+ep,raw,new(),true);
    return JsonNode.Parse(File.ReadAllBytes(Directory.GetFiles(AuthCapture.CaptureDir,ep+"__*.sanitized.json").Single()))["payload"];
   }
   var clean=Capture("sample","""{"dmm_user_id":1,"friend_user_id":2,"user_data":{"name":"x","id":3},"rows":[{"nickname":"x","profile_message":"x","user_data":[{"name":"x"}],"name":"keep"}]}""");
   Check("strip-personal-fields",JsonNode.DeepEquals(clean,JsonNode.Parse("""{"user_data":{"id":3},"rows":[{"user_data":[{}],"name":"keep"}]}""")));
   var rawText=Capture("html","<p>?opensocial_viewer_id=private1&session_id=private2 access_token: 'private3' \"auth_token\":\"private4\"</p>");
   Check("scrub-raw-tokens",!rawText.GetValue<string>().Contains("private"));
  }
  static async Task PlateAndObjectChecks(string root){
   Start("objects");
   var plates=Directory.GetFiles(Path.Combine(root,"translations/ko/display/gacha/plates"),"*.png")
    .OrderBy(p=>p).Take(3).Select(File.ReadAllBytes).ToArray();
   var png2=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+ip1sAAAAASUVORK5CYII=");
   string PlateRel(string sha)=>"display/gacha/plates/"+sha+".png";
   void Offer(string rev,byte[] image,byte[] plate){
    Host(rev,image);
    var key=Sha(plate);
    var (width,height)=PngSize(plate);
    var meta=new{file=PlateRel(key),width,height,bytes=plate.Length};
    var route=new{id=1,sub=false,size=new[]{2000,720},url="https://lilyange.webaccel.saikyo.biz/img/mgacha/1/gacha_img",
     labels=new[]{new object[]{0,0,width/2,height/2,0,0,0,key}}};
    Modify(Rel("gacha"),JsonSerializer.SerializeToUtf8Bytes(new{schema=2,test=rev,enabled=true,
     plates=new Dictionary<string,object>{{key,meta}},routes=new Dictionary<string,object>{{new string('a',64),route}}}));
    Source["translations/ko/"+meta.file]=plate;
   }
   Offer("A",Png1,plates[0]);
   var key=Sha(plates[0]);var path=Png(key);
   Check("external-plate-download",await Sync()&&Verified(path,key));
   var first=kinds.Select(k=>Resolve(k,"active")).ToArray();
   PngChecks=0;ColdState();Restore();
   Check("plate-metadata-restore",StatusName("gacha")=="A" && ImageRoot!=null && PngChecks==0);
   var bad=(byte[])plates[0].Clone();bad[42]^=1;
   File.WriteAllBytes(path,bad);
   var size=PngSize(plates[0]);
   bool rejected=false;
   try {Display.ReadPlate(key,bad.Length,size.width,size.height);}catch(InvalidDataException){rejected=true;}
   Check("tampered-plate",rejected&&ImageCorrupted);
   Check("plate-repair",await Sync()&&Verified(path,key)&&!ImageCorrupted);
   File.WriteAllBytes(path,bad[..30]);ColdState();Restore();
   Check("short-plate-rejected",StatusName("gacha")==null);
   Check("short-plate-repair",await Sync()&&Verified(path,key));
   PngChecks=0;Now=Now.AddMinutes(20);
   Check("unchanged-20-minute-zero-png-hashes",await Sync()&&PngChecks==0,"checks="+PngChecks);
   var broken=(byte[])Png1.Clone();broken[43]^=1;
   File.WriteAllBytes(Png(Sha(Png1)),broken);
   FlagAssetCorrupted();
   Check("flag-forces-repair",await Sync()&&PngChecks>0&&!ImageCorrupted&&Verified(Png(Sha(Png1)),Sha(Png1)));
   Offer("B",Png1,plates[1]);Check("objects-B",await Sync());
   Offer("C",png2,plates[2]);Check("objects-C",await Sync());
   Check("empty-sets-deleted",first.All(dir=>!Directory.Exists(dir)));
   var retained=new[]{Png1,png2,plates[1],plates[2]}.Select(b=>Png(Sha(b))).ToArray();
   var orphan=Png(Sha("orphan"u8.ToArray()));
   var fresh=Png(Sha("fresh"u8.ToArray()));
   File.WriteAllBytes(orphan,Png1);File.WriteAllBytes(fresh,Png1);
   foreach(var p in retained.Append(path).Append(orphan))File.SetLastWriteTimeUtc(p,DateTime.UtcNow.AddHours(-1));
   foreach(var k in new[]{"images","gacha"}){
    var file=Path.Combine(Resolve(k,"previous"),k=="images"?Catalog:Rel(k));
    var prior=File.ReadAllBytes(file);
    File.WriteAllText(file,"{}");TrimCompletedSets();
    Check("gc-abort-"+k,File.Exists(orphan));
    File.WriteAllBytes(file,prior);
   }
   TrimCompletedSets();
   Check("gc-keeps-active-and-previous",retained.All(File.Exists));
   Check("gc-removes-only-old-orphans",!File.Exists(path)&&!File.Exists(orphan)&&File.Exists(fresh));
  }
  static async Task Retry(){
   Start("clock");Requests=Delays=0;
   Pause=new(TaskCreationOptions.RunContinuationsAsynchronously);
   var pending=SyncWithRetryAsync();
   await SyncWithRetryAsync();Check("no-duplicate-sync",Requests==1);
   Pause.SetResult();await pending;Check("retry-count",Requests==4&&Delays==3);
   Requests=Delays=0;nextSync=Now.AddMinutes(20);Now=Now.AddMinutes(19);
   TickSync();await Task.Delay(40);Check("no-early-sync",Requests==0);
   Now=Now.AddMinutes(1);TickSync();
   for(int i=0;i<100 && (Requests<4||_syncRunning!=0);i++)await Task.Delay(10);
   Check("periodic-20-min",Requests==4&&Delays==3&&nextSync==Now.AddMinutes(20));
  }
  public static async Task<int> Main(string[] args){
   try {
    PrivacyAndConfig();await PlateAndObjectChecks(args[1]);
    await Startup();await Generations();await Damage();await Interruptions();await Retry();
    await Boundaries();await Withdraw(args[1]);
    if(args.Length>2) {
      Start("live");var path=Path.Combine(args[2],Catalog);
      var e=CheckedImages(File.ReadAllText(path));
      Host("full");Modify(Catalog,File.ReadAllBytes(path));
      foreach(var row in e)Source["translations/ko/"+row.File]=File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(path),row.File));
      Check("full-catalog-sync",await Sync()&&ImagePatch.Loaded==Sha(Source[Catalog]),"entries="+e.Count);
      ColdState();Restore();
      Check("full-catalog-restore",ImageRoot!=null&&ImagePatch.Loaded==Sha(Source[Catalog]));
    }
   }catch(Exception ex){Console.Error.WriteLine(ex);Check("driver-completed",false,ex.GetType().Name);}
   string json=JsonSerializer.Serialize(new{total=cases.Count,failures,cases},new JsonSerializerOptions{WriteIndented=true});
   File.WriteAllText(args[0],json);
   Console.WriteLine($"STORAGE {cases.Count} checks, {failures} failures");
   return failures==0?0:1;
  }
 }
}
