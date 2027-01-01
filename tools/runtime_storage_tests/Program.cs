using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Collections.Concurrent;
using System.Net;
using static LilyMod.FakeHttp;
using static MelonLoader.Utils.MelonEnvironment;

namespace UnityEngine {
 public enum TextureFormat {RGBA32}
 public enum TextureWrapMode {Clamp}
 public enum FilterMode {Bilinear}
 public class Texture2D {
  public bool isReadable=>true;
  public int width,height; public string name; public FilterMode filterMode; public TextureWrapMode wrapMode;
  public Texture2D(int w,int h,TextureFormat f,bool mip){width=w;height=h;}
 }
 public static class Object {
  public static int Destroyed;
  public static void Destroy(Texture2D t)=>Destroyed++;
  public static void Destroy(object item){}
  public static T FindObjectOfType<T>()=>default;
 }
 public static class ImageConversion {
  public static int Calls;public static string Mode;
  public static bool LoadImage(Texture2D tex,byte[] bytes,bool discard){
   Calls++;
   if(Mode=="throw")throw new InvalidOperationException("mock decode");
   if(Mode=="false")return false;
   (tex.width,tex.height)=LilyMod.LilytransStore.PngSize(bytes);
   if(Mode=="dimensions")tex.width++;
   return true;
  }
 }
}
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
  internal static void ImagesChanged(){}
  static void DropTiles(){}
  static void UndoFortune(){}
 }

 internal class BodyFault(byte[] data,string mode):MemoryStream(data) {
  public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken token=default){
   if(Position>0 && Position<Length) {
    if(mode=="disconnect"){throw new IOException("test reset");}
    if(mode=="idle")await Task.Delay(Timeout.Infinite,token);
    if(mode=="slow")await Task.Delay(55,token);
   }
   return await base.ReadAsync(buffer[..Math.Min(4,buffer.Length)],token);
  }
 }
 internal class FakeHttp : HttpMessageHandler {
  internal static Func<string,byte[],HttpResponseMessage> Override;
  internal static TimeSpan Limit=TimeSpan.FromMinutes(8);
  internal static long Now=0;
  internal static ConcurrentDictionary<string,byte[]> Source=new();
  internal static int Requests,Delays,PngChecks;
  internal static int RevisionId;
  internal static Action<string> BeforeWrite,BeforeMove;
  internal static TaskCompletionSource Pause;
  internal static Action DuringRefresh;
  internal static Action AfterSlot;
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
   if(Override?.Invoke(key,bytes) is {} response)return response;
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
   imageDamage.Complete(imageDamage.Snapshot());plateDamage.Complete(plateDamage.Snapshot());
   imageHashes=new();plateStamps=new();DisplayRoots.Clear();
   ImageRoot=null;CoreRoot=null;CoreReady=false;PendingImageReload=false;lastGood="";confirmedThisRun=false;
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
   Check("same-size-boot-metadata",ImageRoot!=null && !ImagePending);
   Check("same-size-corruption",ImagePatch.VerifiedPayload("sprite:F:1x1",Sha(Png1))==null && ImagePending);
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
   Check("tampered-plate",rejected&&PlatePending&&!ImagePending);
   Check("plate-repair",await Sync()&&Verified(path,key)&&!PlatePending);
   var timestamp=File.GetLastWriteTimeUtc(path);
   File.WriteAllBytes(path,bad);File.SetLastWriteTimeUtc(path,timestamp);
   FlagPlateCorrupted(key);Override=(k,b)=>k.Contains("/plates/")?new HttpResponseMessage(HttpStatusCode.BadGateway):null;
   PngChecks=0;
   Check("failed-plate-independent",!await Sync()&&PlatePending&&!ImagePending&&PngChecks==1);
   Override=null;
   Check("failed-plate-recovery-same-stamp",await Sync()&&Verified(path,key)&&!PlatePending);
   File.WriteAllBytes(path,bad[..30]);ColdState();Restore();
   Check("short-plate-rejected",StatusName("gacha")==null);
   Check("short-plate-repair",await Sync()&&Verified(path,key));
   PngChecks=0;Now=Now+1200000L;
   Check("unchanged-20-minute-zero-png-hashes",await Sync()&&PngChecks==0,"checks="+PngChecks);
   var broken=(byte[])Png1.Clone();broken[43]^=1;
   File.WriteAllBytes(Png(Sha(Png1)),broken);
   FlagAssetCorrupted();
   Check("flag-forces-repair",await Sync()&&PngChecks>0&&!ImagePending&&Verified(Png(Sha(Png1)),Sha(Png1)));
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
    Check("gc-restored-"+k,File.ReadAllBytes(file).SequenceEqual(prior));
    File.WriteAllBytes(file,prior);
   }
   TrimCompletedSets();
   Check("gc-keeps-active-and-previous",retained.All(File.Exists));
   Check("gc-removes-only-old-orphans",!File.Exists(path)&&!File.Exists(orphan)&&File.Exists(fresh));
   var pointer=Pointer("images","previous");
   var content=File.ReadAllBytes(pointer);
   File.WriteAllBytes(orphan,Png1);File.SetLastWriteTimeUtc(orphan,DateTime.UtcNow.AddDays(-1));
   File.WriteAllText(pointer,"");TrimCompletedSets();
   Check("broken-pointer-retain-valid-catalogs",!File.Exists(orphan)&&retained.All(File.Exists)&&new FileInfo(pointer).Length==0);
   File.WriteAllBytes(pointer,content);
   var prev=Path.Combine(Resolve("images","previous"),Catalog);
   File.WriteAllBytes(orphan,Png1);File.SetLastWriteTimeUtc(orphan,DateTime.UtcNow.AddDays(-1));
   using(var locked=File.Open(prev,FileMode.Open,FileAccess.Read,FileShare.None)) {
    TrimCompletedSets();
    Check("busy-previous-postpones",File.Exists(orphan)&&retained.All(File.Exists));
   }
   TrimCompletedSets();Check("gc-retry",!File.Exists(orphan)&&retained.All(File.Exists));
   foreach(string family in new[]{"images","gacha"}) {
    var dir=Resolve(family,"previous");
    var file=Path.Combine(dir,family=="images"?Catalog:Rel(family));
    var copy=Pointer(family,"rollback");var expected=File.ReadAllBytes(file);
    foreach(var mode in new[]{"missing","oversize","folder","bad-copy"}) {
     File.WriteAllBytes(orphan,Png1);File.SetLastWriteTimeUtc(orphan,DateTime.UtcNow.AddDays(-1));
     if(mode=="oversize"){using var f=File.OpenWrite(file);f.SetLength(33554432);}
     else if(mode=="folder")Directory.Move(dir,dir+".aside");
     else File.Delete(file);
     if(mode=="bad-copy") {
      File.WriteAllText(copy,"bad");TrimCompletedSets();
      Check("unverified-backup-"+family,!File.Exists(file)&&File.Exists(orphan));
      File.WriteAllBytes(copy,expected);
     }
     TrimCompletedSets();
     Check("restore-"+family+"-"+mode,File.Exists(orphan)&&Verified(file,Sha(expected))&&retained.All(File.Exists));
     TrimCompletedSets();
     Check("resume-"+family+"-"+mode,!File.Exists(orphan)&&retained.All(File.Exists));
    }
   }
   FlagPlateCorrupted(Sha(plates[2]));
   Host("inactive");Check("inactive-preserves-damage",await Sync()&&PlatePending);
   Offer("enabled",plates[2],plates[2]);
   var shared=JsonNode.Parse(Source[Catalog]);
   var shape=PngSize(plates[2]);
   shared["images"][0]["width"]=shape.width;
   shared["images"][0]["height"]=shape.height;
   Modify(Catalog,Encoding.UTF8.GetBytes(shared.ToJsonString()));
   Check("reactivation-clears-damage",await Sync()&&!PlatePending);
   var common=Sha(plates[2]);
   FlagPlateCorrupted(common);Check("shared-hash-reports-image",ImagePending&&PlatePending);
   Check("shared-clean",await Sync()&&!ImagePending&&!PlatePending);
   FlagAssetCorrupted(common);Check("shared-hash-reports-plate",ImagePending&&PlatePending);
   Check("shared-clean-reverse",await Sync()&&!ImagePending&&!PlatePending);
  }
  static bool ImagePending=>imageDamage.Pending(imageDamage.Snapshot());
  static bool PlatePending=>plateDamage.Pending(plateDamage.Snapshot());
  static async Task RepairChecks(){
   Start("during-refresh");Host("A");RevisionId=1;
   await Sync();Host("B");
   var file=Png(Sha(Png1));var bad=Png1.ToArray();bad[^1]^=1;
   void Report(){File.WriteAllBytes(file,bad);RevisionId++;FlagAssetCorrupted(Sha(Png1));}
   DuringRefresh=Report;
   try{Check("late-report-preserved",await Sync()&&ImagePending&&!Verified(file,Sha(Png1)));}
   finally{DuringRefresh=null;}
   Check("late-report-repaired",await Sync()&&!ImagePending&&Verified(file,Sha(Png1)));
   Report();Config.EnableImageTranslation=false;
   Check("images-off-retain-report",await Sync()&&ImagePending);
   Config.EnableImageTranslation=true;
   Check("images-on-repair",await Sync()&&!ImagePending&&Verified(file,Sha(Png1)));
   RevisionId=0;FlagAssetCorrupted();
   Modify(Rel("news"),"{\"schema\":1,\"enabled\":1}"u8.ToArray());
   Check("repair-independent-of-news",!await Sync()&&!ImagePending);
   PngChecks=0;
   Check("news-failure-no-repeat-png",!await Sync()&&PngChecks==0);
   string Reason()=>JsonNode.Parse(File.ReadAllBytes(Path.Combine(RootDir,"translation-status.json")))["reason"]?.ToString();
   foreach(string type in new[]{"missing","string","width","path"}){
    Host("B");
    var image=ImageRoot;var gacha=DisplayRoots["gacha"].dir;
    if(type is "width" or "path"){
     var doc=JsonNode.Parse(Source[Catalog]);var item=doc["images"][0];
     if(type=="width")item["width"]=1.5;else item["path"]=123;
     Modify(Catalog,Encoding.UTF8.GetBytes(doc.ToJsonString()));
    }else Modify(Rel("gacha"),Encoding.UTF8.GetBytes(type=="missing"?"{\"schema\":2}":"{\"schema\":2,\"enabled\":\"true\"}"));
    Check("invalid-field-"+type,!await Sync()&&Reason()=="invalid"&&SyncCaption=="번역 자료 확인 필요"&&
     ImageRoot==image&&DisplayRoots["gacha"].dir==gacha);
   }
   Host("C");Display.Fault="news";
   Check("real-apply-still-apply",!await Sync()&&Reason()=="apply");
   Check("clean-recovery",await Sync());
  }
  static bool PhaseIs(string value)=>JsonNode.Parse(File.ReadAllBytes(Path.Combine(RootDir,"translation-status.json")))["phase"].ToString()==value;
  static async Task Transfers(){
   foreach(string mode in new[]{"disconnect","idle","slow","503","404","digest","move","repeated"}){
    Start("transfer-"+mode);Host("A");await Sync();
    string old=CoreRoot;
    Host("B");
    Modify(CoreFiles[1],"{\"name\":\"B\"}"u8.ToArray());
    Modify(CoreFiles[2],"{\"/a\":{\"x\":{\"y\":\"b\"}}}"u8.ToArray());
    int calls=0,ui=0;
    Override=(k,b)=>{
     if(k==CoreFiles[0])ui++;
     if(k!=CoreFiles[2])return null;
     if(++calls>1 && mode!="repeated")return null;
     if(mode=="move")return null;
     if(mode=="503")return new(HttpStatusCode.ServiceUnavailable);
     if(mode=="404")return new(HttpStatusCode.NotFound);
     if(mode=="digest")return new(HttpStatusCode.OK){Content=new ByteArrayContent("bad"u8.ToArray())};
     return new(HttpStatusCode.OK){Content=new StreamContent(new BodyFault(b,mode=="repeated"?"disconnect":mode))};
    };
    if(mode=="move")BeforeMove=path=>{if(path.EndsWith("api_dict.json"))throw new IOException("test storage");};
    bool ok=await Sync();
    bool immediate=mode is "disconnect" or "idle" or "slow" or "503";
    int expected=mode is "disconnect" or "idle" or "503" or "repeated"?2:1;
    Check("transfer-"+mode,calls==expected && ui==1 && ok==immediate &&
      (ok?CoreRoot!=old && NativeUiPatch.Last=="current":
          CoreRoot==old && StatusName("news")=="B" && PhaseIs("partial") &&
          SyncCaption==(mode=="move"?"번역 저장 실패":mode=="repeated"?"번역 일부 갱신":"번역 자료 확인 필요")),
      $"calls={calls} ui={ui} status={NativeUiPatch.Last}");
    BeforeMove=null;Override=null;
    if(!ok){
     Response=k=>{if(k==CoreFiles[0]||k==CoreFiles[1])throw new Exception("duplicate fetch");return Task.CompletedTask;};
     Check("resume-"+mode,await Sync() && CoreRoot!=old && SyncCaption=="번역 최신 상태");
     Response=null;
    }
   }
   string path="translations/ko/scenarios/test.json";
   var data=Source[path]="{\"story\":\"reading\"}"u8.ToArray();
   int tries=0;
   Override=(k,b)=>++tries==1?new(HttpStatusCode.OK){Content=new StreamContent(new BodyFault(data,"idle"))}:null;
   Check("scenario-stalled-body",(await Download(path,Sha(data),CancellationToken.None)).SequenceEqual(data)&&tries==2);
   tries=0;
   using(var cancel=new CancellationTokenSource(45)){
    try{await Download(path,Sha(data),cancel.Token);Check("cancel-without-retry",false);}
    catch(OperationCanceledException){Check("cancel-without-retry",tries==1);}
   }
   Override=null;
   var counters=new ConcurrentDictionary<string,int>();
   int running=0,peak=0;
   Response=async k=>{
    if(counters.AddOrUpdate(k,1,(_,n)=>n+1)==1)throw new IOException();
    int count=Interlocked.Increment(ref running);
    lock(counters)peak=Math.Max(peak,count);
    await Task.Delay(45);Interlocked.Decrement(ref running);
   };
   await Task.WhenAll(Enumerable.Range(1,6).Select(i=>{
    string k="translations/ko/images/batch"+i+".png";Source[k]=Png1;
    return Download(k,Sha(Png1),CancellationToken.None);
   }));
   Response=null;
   Check("transfer-bounded-retries",peak<=2 && counters.Values.All(n=>n==2) && ImageRetries.CurrentCount==2,"peak="+peak);
  }
  static async Task Retry(){
   Start("clock");Requests=Delays=0;
   Pause=new(TaskCreationOptions.RunContinuationsAsynchronously);
   var pending=SyncWithRetryAsync();
   await SyncWithRetryAsync();Check("no-duplicate-sync",Requests==1);
   Pause.SetResult();await pending;Check("retry-count",Requests==4&&Delays==3);
   Requests=Delays=0;nextSync=Now+1200000L;Now=Now+1140000L;
   TickSync();await Task.Delay(40);Check("no-early-sync",Requests==0);
   Now=Now+60000L;TickSync();
   for(int i=0;i<100 && (Requests<4||_syncRunning!=0);i++)await Task.Delay(10);
   Check("periodic-20-min",Requests==4&&Delays==3&&nextSync==Now+1200000L);
  }
  static async Task ReleaseChecks(){
   Start("final-sync");Host("A");await Sync();
   string Reason()=>JsonNode.Parse(File.ReadAllBytes(Path.Combine(RootDir,"translation-status.json")))["reason"]?.ToString();
   async Task Period(){
    TickSync();
    for(int i=0;i<1500&&(Requests==0||_syncRunning!=0);i++){MainStep();Display.Tick();await Task.Delay(2);}
   }
   var a=CoreRoot;
   foreach(string state in new[]{"missing","corrupt"}){
    var ptr=Pointer("core","previous");
    if(state=="corrupt")File.WriteAllText(ptr,"");
    var orphan=Path.Combine(Sets,"core-"+new string('d',64));
    var done=Path.Combine(Sets,"core-"+new string('e',64));
    var stale=Path.Combine(orphan,UiRel);
    var safe=Path.Combine(done,UiRel);
    AtomicWriteBytes(stale,Source[UiRel]);AtomicWriteBytes(safe,Source[UiRel]);
    AtomicWriteBytes(Path.Combine(done,"manifest.json"),Source["manifest.json"]);
    var past=DateTime.UtcNow.AddDays(-3);
    foreach(var p in new[]{stale,safe})File.SetLastWriteTimeUtc(p,past);
    foreach(var p in new[]{orphan,done})Directory.SetLastWriteTimeUtc(p,past);
    TrimCompletedSets();
    Check("gc-"+state+"-previous",!File.Exists(stale)&&File.Exists(safe)&&File.Exists(Path.Combine(a,UiRel))&&Resolve("core","active")==a);
   }
   Now=0;nextSync=long.MinValue;Requests=Delays=0;
   var m=JsonNode.Parse(Source["manifest.json"]);m["schema"]=2;
   Source["manifest.json"]=Encoding.UTF8.GetBytes(m.ToJsonString());
   await Period();
   Check("new-schema-first-tick",Requests==1&&Delays==0&&nextSync==1200000L&&NativeUiPatch.Last!="current"&&Reason()=="schema"&&SyncCaption=="모드 업데이트 필요"&&CoreRoot==a);
   Host("A");Requests=0;Now=1199999;TickSync();await Task.Delay(10);
   Check("schema-no-early-retry",Requests==0);
   Now++;await Period();
   Check("rollback-periodic-recovery",Requests==1&&NativeUiPatch.Last=="current"&&Reason()==null);
   Modify(Rel("gacha"),"{\"schema\":3,\"enabled\":false}"u8.ToArray());
   Requests=Delays=0;await SyncWithRetryAsync();
   Check("display-new-schema",Requests==1&&Delays==0&&Reason()=="schema"&&NativeUiPatch.Last!="current"&&StatusName("gacha")=="A");
   Host("A");await Sync();Requests=Delays=0;
   Source["manifest.json"]="{"u8.ToArray();await SyncWithRetryAsync();
   Check("malformed-200-receipt",Requests==4&&Delays==3&&Reason()=="invalid"&&NativeUiPatch.Last!="current"&&CoreRoot==a);
   Host("A");await Sync();
   Response=k=>throw new HttpRequestException(HttpRequestError.SecureConnectionError,"test",new IOException("nested",new System.Security.Authentication.AuthenticationException()));
   Check("authentication-receipt",!await Sync()&&Reason()=="authentication"&&NativeUiPatch.Last!="current"&&SyncCaption=="시간·인증서 확인");
   Response=null;
   foreach(var reason in new[]{"space","write"}){
    Host("A");await Sync();
    Modify(UiRel,"{\"key\":\"changed\"}"u8.ToArray());
    BeforeMove=p=>{if(p.EndsWith("ui.json"))throw new IOException("test",reason=="space"?unchecked((int)0x80070070):0);};
    Check("receipt-"+reason,!await Sync()&&Reason()==reason&&NativeUiPatch.Last!="current"&&CoreRoot==a&&PhaseIs("cached"));
    BeforeMove=null;
   }
   PendingFontReload=false;Host("B");
   Check("same-font-unchanged",await Sync()&&!PendingFontReload);
   Modify(FontRel,Source[FontRel].Append((byte)0).ToArray());
   Check("changed-font-refresh",await Sync()&&PendingFontReload);
  }
  static async Task ReuseChecks() {
   Start("revisions");Host("A");RevisionId=1;
   try {
    Check("revisions-initial",await Sync());
    PngChecks=0;Modify(Catalog,Source[Catalog].Append((byte)32).ToArray());
    Check("verified-object-reused",await Sync()&&PngChecks==0);
    var png=Png(Sha(Png1));
    var spec=(1,1,Png1.Length);
    var ui=Path.Combine(CoreRoot,UiRel);
    Check("checked-session",VerifiedCore(ui,Sha(Source[UiRel]))&&VerifiedImage(png,Sha(Png1),spec,out _));
    bool rejected=false;
    try{VerifiedImage(png,Sha(Png1),(1,2,Png1.Length),out _);}catch(InvalidDataException){rejected=true;}
    Check("same-hash-new-spec",rejected);
    foreach(var path in new[]{ui,png}) {
     var mtime=File.GetLastWriteTimeUtc(path);
     var bytes=File.ReadAllBytes(path);bytes[^1]^=1;
     File.WriteAllBytes(path,bytes);File.SetLastWriteTimeUtc(path,mtime);
    }
    RevisionId++;
    Check("revision-changed-same-length-and-time",!VerifiedCore(ui,Sha(Source[UiRel]))&&!VerifiedImage(png,Sha(Png1),spec,out _));
    FlagAssetCorrupted();PngChecks=0;
    Check("repair-recheck",await Sync()&&PngChecks>=2&&Verified(ui,Sha(Source[UiRel]))&&Verified(png,Sha(Png1)));
    PngChecks=0;
    Check("always-verify-new-write",VerifiedImage(png,Sha(Png1),spec,out _,fresh:true)&&PngChecks==1);
    RevisionId=0;PngChecks=0;
    Check("unknown-revision-full-check",VerifiedImage(png,Sha(Png1),spec,out _)&&PngChecks==1);
   } finally {RevisionId=0;Proofs.Clear();}
  }
  static async Task UpdateChecks() {
   Start("schema-pressure");Host("A");await Sync();
   var original=ImageRoot;
   var good=Source[Catalog];
   foreach(string value in new[]{"99","0","null","\"1\"","-1","1.5","absent"}) {
    var doc=JsonNode.Parse(good);
    if(value=="absent")doc.AsObject().Remove("schema");else doc["schema"]=JsonNode.Parse(value);
    Modify(Catalog,JsonSerializer.SerializeToUtf8Bytes(doc));
    Requests=Delays=0;await SyncWithRetryAsync();
    var reason=JsonNode.Parse(File.ReadAllBytes(Path.Combine(RootDir,"translation-status.json")))["reason"]?.ToString();
    Check("image-schema-"+value,ImageRoot==original&&Resolve("images","active")==original&&
      NativeUiPatch.Last!="current"&&reason==(value=="99"?"schema":"invalid")&&Requests==(value=="99"?1:4));
   }
   Modify(Catalog,good);Check("image-schema-recovered",await Sync()&&ImageRoot==original);
   var url=Config.CdnBaseUrl;
   HttpResponseMessage Throttle(int code,string header) {
    var res=new HttpResponseMessage((HttpStatusCode)code);
    res.Headers.TryAddWithoutValidation("Retry-After",header);
    return res;
   }
   Now=1000;Requests=Delays=0;
   int calls=0;
   Override=(k,b)=>{calls++;return Throttle(429,"120");};
   await SyncWithRetryAsync();
   Check("429-scheduled",calls==1&&Delays==0&&nextSync==121000&&NativeUiPatch.Last=="current");
   ObserveLimit(url,Throttle(503,"10"));
   Check("limit-only-extends",LimitedUntil(url)==121000&&LimitedUntil("https://other.invalid")<0);
   Now=120999;TickSync();
   int skipped=0;
   Response=k=>throw new Exception("network during cooldown");
   foreach(var path in new[]{ImageRel,UiRel,"translations/ko/scenarios/one.json"}) {
    try{await Download(path,null,CancellationToken.None);}
    catch(HttpRequestException e)when((int?)e.StatusCode==429){skipped++;}
   }
   Check("shared-cooldown",skipped==3&&calls==1&&StoryRetries.CurrentCount==2&&ImageRetries.CurrentCount==2);
   try{await Download(UiRel,null,new CancellationToken(true));Check("cancel-cooldown",false);}
   catch(OperationCanceledException){Check("cancel-cooldown",true);}
   Response=null;Override=null;
   Now=121000;Requests=0;TickSync();
   for(int i=0;i<1500&&(Requests==0||_syncRunning!=0);i++){MainStep();Display.Tick();await Task.Delay(2);}
   Check("429-auto-resume",Requests==1&&_syncRunning==0&&NativeUiPatch.Last=="current");
   var date=DateTimeOffset.FromUnixTimeSeconds(1000000000);
   var busy=Throttle(503,date.AddSeconds(90).ToString("R"));busy.Headers.Date=date;
   calls=0;Override=(k,b)=>{calls++;return busy;};
   await SyncWithRetryAsync();Override=null;
   Check("503-http-date",calls==1&&LimitedUntil(url)==Now+90000);
   Now+=90000;
   foreach(var bad in new[]{"nonsense","-1","0"})ObserveLimit(url,Throttle(429,bad));
   ObserveLimit(url,Throttle(500,"300"));
   Check("malformed-ignored",LimitedUntil(url)==Now&&await Sync());
   Limits.Clear();
  }
  static async Task Stability() {
   Start("receipt");Host("A");await Sync();
   string file=Path.Combine(RootDir,"translation-status.json");
   string Phase()=>JsonNode.Parse(File.ReadAllText(Path.Combine(RootDir,"translation-status.json")))["phase"].ToString();
   var prior=File.ReadAllText(file);
   Response=k=>throw new HttpRequestException(HttpRequestError.NameResolutionError,"offline");
   Pause=new(TaskCreationOptions.RunContinuationsAsynchronously);
   var check=SyncWithRetryAsync();
   Check("receipt-while-rechecking",NativeUiPatch.Last=="current"&&SyncCaption=="번역 업데이트 확인 중"&&File.ReadAllText(file)==prior);
   Pause.SetResult();await check;Pause=null;Response=null;
   Check("offline-after-success",NativeUiPatch.Last=="current"&&Phase()=="cached"&&SyncCaption=="기존 번역 사용 중");
   foreach(var code in new[]{HttpStatusCode.TooManyRequests,HttpStatusCode.InternalServerError}){
    Requests=Delays=0;
    Override=(k,b)=>k=="manifest.json"?new(code):null;
    await SyncWithRetryAsync();
    Check("server-recheck-"+code,Requests==4&&Delays==3&&Phase()=="cached"&&NativeUiPatch.Last=="current"&&
          SyncCaption=="기존 번역 사용 중"&&JsonNode.Parse(File.ReadAllText(file))["reason"].ToString()=="network");
    Host("A");Modify(UiRel,"{\"key\":\"not-applied\"}"u8.ToArray());
    Override=(k,b)=>k==UiRel?new(code):null;
    Check("server-known-update-"+code,!await Sync()&&Phase()=="cached"&&NativeUiPatch.Last!="current"&&_ui["key"]=="A");
    Override=null;Host("A");await Sync();
   }
   var core=CoreRoot;var images=ImageRoot;
   Host("A");Modify(UiRel,"{\"key\":\"B\"}"u8.ToArray());
   Override=(k,b)=>k==UiRel?new(HttpStatusCode.NotFound):null;
   Check("unchanged-is-not-partial",!await Sync()&&core==CoreRoot&&images==ImageRoot&&Phase()=="cached"&&NativeUiPatch.Last!="current");
   Host("B");var cycle=new SyncCycle();
   async Task<bool> Next() {
    var t=SyncFromCdnAsync(CancellationToken.None,cycle);
    for(int n=0;n<1000&&!t.IsCompleted;n++){MainStep();Display.Tick();await Task.Delay(2);}
    return await t.WaitAsync(TimeSpan.FromSeconds(1));
   }
   Check("switched-is-partial",!await Next()&&StatusName("news")=="B"&&core==CoreRoot&&Phase()=="partial");
   Source.TryRemove("manifest.json",out _);
   Check("keep-partial-through-manifest-error",!await Next()&&Phase()=="partial"&&NativeUiPatch.Last!="current");
   Override=null;Host("B");
   Check("partial-to-current",await Next()&&NativeUiPatch.Last=="current"&&Phase()=="current");
   Config.EnableImageTranslation=false;
   Check("disabled-survives-sync",await Sync()&&NativeUiPatch.Last=="images disabled"&&SyncCaption=="이미지 번역 꺼짐");
   Config.EnableImageTranslation=true;
   Check("enabled-again",await Sync()&&NativeUiPatch.Last=="current");
   prior=File.ReadAllText(file);
   Host("C");var requests=new List<string>();
   Response=k=>{requests.Add(k);if(k==UiRel)InFlight.Cancel();return Task.CompletedTask;};
   Check("shutdown-no-status-write",!await Sync()&&File.ReadAllText(file)==prior&&NativeUiPatch.Last=="current"
    &&requests.SequenceEqual(new[]{"manifest.json",UiRel}));
   Response=null;Host("B");
   Pause=new(TaskCreationOptions.RunContinuationsAsynchronously);
   Limit=TimeSpan.FromMilliseconds(60);Requests=Delays=0;
   await SyncWithRetryAsync();
   Check("internal-deadline-keeps-outer-loop",Requests==4&&Delays==3&&Phase()=="cached"&&NativeUiPatch.Last=="current");
   Limit=TimeSpan.FromMinutes(8);Pause=null;
   Start("empty-offline");Response=k=>throw new HttpRequestException(HttpRequestError.NameResolutionError,"offline");await SyncWithRetryAsync();Response=null;
   Check("first-offline-no-cache",Phase()=="deferred"&&SyncCaption=="네트워크 연결 대기"&&NativeUiPatch.Last!="current");

   Start("stale-core");Host("A");await Sync();var first=CoreRoot;
   Host("B");Modify(CoreFiles[2],"{\"/a\":{\"x\":{\"y\":\"b\"}}}"u8.ToArray());
   var incomplete=CoreDir(Manifest(Encoding.UTF8.GetString(Source["manifest.json"])));
   Override=(k,b)=>k==CoreFiles[2]?new(HttpStatusCode.NotFound):null;
   await Sync();Override=null;
   string saved=Path.Combine(incomplete,UiRel);
   Host("C");await Sync();
   Check("keep-recent-incomplete",File.Exists(saved)&&!File.Exists(Path.Combine(incomplete,"manifest.json")));
   var old=DateTime.UtcNow.AddDays(-3);
   Directory.SetLastWriteTimeUtc(incomplete,old);TrimCompletedSets();
   Check("keep-recent-content",File.Exists(saved));
   var unknown=Path.Combine(incomplete,"other");
   File.WriteAllText(unknown,"keep");
   foreach(var path in Directory.EnumerateFiles(incomplete,"*",SearchOption.AllDirectories))File.SetLastWriteTimeUtc(path,old);
   Directory.SetLastWriteTimeUtc(incomplete,old);
   TrimCompletedSets();
   Check("remove-stale-core-only",!File.Exists(saved)&&File.Exists(unknown)&&File.Exists(Path.Combine(first,UiRel))&&File.Exists(Path.Combine(CoreRoot,UiRel)));
   var socket=new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionReset);
   HttpRequestException Tls(Exception e)=>new(HttpRequestError.SecureConnectionError,"test",e);
   var auth=new System.Security.Authentication.AuthenticationException("test",socket);
   Check("tls-io-and-reset",Transient(Tls(new IOException()))&&Transient(Tls(socket))&&Transient(Tls(new IOException("nested",socket))));
   Check("no-retry-authentication",!Transient(Tls(auth))&&!Transient(Tls(new IOException("nested",auth)))&&!Transient(new IOException("outer",auth))&&!Transient(Tls(null)));
   int tries=0;
   Response=k=>{if(++tries==1)throw Tls(new IOException());return Task.CompletedTask;};
   Check("tls-io-recovery",(await Download(UiRel,Sha(Source[UiRel]),default)).SequenceEqual(Source[UiRel])&&tries==2);
   tries=0;Response=k=>{tries++;throw Tls(new IOException("nested",auth));};
   try{await Download(UiRel,Sha(Source[UiRel]),default);Check("tls-refuse-auth",false);}
   catch(HttpRequestException){Check("tls-refuse-auth",tries==1);}
   Response=null;
   Check("bounded-capacity",InitialCapacity(10649821,32<<20)==10649821&&InitialCapacity(20<<20,32<<20)==0&&
     InitialCapacity(null,32<<20)==0&&InitialCapacity(3000000,2<<20)==0&&InitialCapacity(-1,2<<20)==0);
   using(var ms=new MemoryStream(4)){
    ms.Write(new byte[]{1,2,3});Check("no-padding",ExactBytes(ms).SequenceEqual(new byte[]{1,2,3}));
    ms.WriteByte(4);Check("exact-array-reused",ReferenceEquals(ms.GetBuffer(),ExactBytes(ms)));
   }
   using(var ms=new MemoryStream(new byte[]{1,2,3},1,2,false,true))
    Check("offset-copy",ExactBytes(ms).SequenceEqual(new byte[]{2,3}));
   Start("interactive");var hits=new ConcurrentDictionary<string,int>();
   var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
   var occupied=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
   using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(8));
   int busy=0;
   Response=async k=>{
    if(hits.AddOrUpdate(k,1,(_,n)=>n+1)==1)throw new IOException();
    if(k.EndsWith(".png")){
     if(Interlocked.Increment(ref busy)==2)occupied.TrySetResult();
     await release.Task.WaitAsync(limit.Token);
    }
   };
   Task<byte[]> Get(string p){Source[p]=Png1;return Download(p,Sha(Png1),limit.Token);}
   var bulk=Task.WhenAll(Get("img1.png"),Get("img2.png"));
   try{
    await occupied.Task.WaitAsync(limit.Token);
    var story=Get("translations/ko/scenarios/scene.json");
    var dict=Get(UiRel);
    await Task.WhenAll(story,dict).WaitAsync(TimeSpan.FromSeconds(2));
    Check("story-and-core-bypass-busy-images",ImageRetries.CurrentCount==0&&hits.Values.All(n=>n==2));
   } finally {release.TrySetResult();await bulk;Response=null;}
   Check("all-slots-released",StoryRetries.CurrentCount==2&&ImageRetries.CurrentCount==2);
  }
  static async Task ProbeChecks(){
   Start("bounded-probes");Host("A");Limits.Clear();Now=5000;
   var url=Config.CdnBaseUrl;
   HttpResponseMessage Busy(string header,int status=429) {
    var msg=new HttpResponseMessage((HttpStatusCode)status);
    msg.Headers.TryAddWithoutValidation("Retry-After",header);
    return msg;
   }
   async Task<bool> Blocked(string path){
    try{await Download(path,null,default);return false;}
    catch(HttpRequestException e) when((int?)e.StatusCode==429){return true;}
   }
   foreach(int status in new[]{404,403,429,503}){
    Limits.Clear();ObserveLimit(url,Busy("30"));Now+=30000;
    Override=(k,b)=>new HttpResponseMessage((HttpStatusCode)status);
    try{await Download(UiRel,null,default);Check("probe-error-"+status,false);}
    catch(HttpRequestException ex){Check("probe-error-"+status,(int?)ex.StatusCode==status);}
    finally{Override=null;}
    Check("probe-scope-"+status,status==404?(await Download(ImageRel,null,default)).SequenceEqual(Png1):await Blocked(ImageRel));
   }
   Limits.Clear();ObserveLimit(url,Busy("30"));Now+=30000;
   Override=(k,b)=>{ObserveLimit(url,Busy("120"));return new(HttpStatusCode.NotFound);};
   try{await Download(UiRel,null,default);Check("late-404",false);}
   catch(HttpRequestException ex){Check("late-404",ex.StatusCode==HttpStatusCode.NotFound&&LimitedUntil(url)==Now+120000);}
   finally{Override=null;Limits.Clear();}
   var far=DateTimeOffset.UtcNow.AddDays(30);
   ObserveLimit(url,Busy(far.ToString("R"),503));
   Check("device-clock-only-cap",LimitedUntil(url)==Now+1800000);
   Limits.Clear();
   var server=Busy(far.ToString("R"));server.Headers.Date=far.AddDays(-3);
   ObserveLimit(url,server);
   Check("server-date-extreme-cap",LimitedUntil(url)==Now+86400000);
   Limits.Clear();ObserveLimit(url,Busy("99999999"));
   Check("delta-extreme-cap",LimitedUntil(url)==Now+86400000);
   Limits.Clear();ObserveLimit(url,Busy("86400"));
   Check("respect-full-day",LimitedUntil(url)==Now+86400000);
   Now+=86400000;Requests=0;
   Pause=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
   var first=Download("manifest.json",null,default);
   try{
    var denied=await Task.WhenAll(Blocked(UiRel),Blocked(ImageRel),Blocked("translations/ko/scenarios/t.json"));
    Check("only-one-probe",denied.All(x=>x)&&Requests==1&&!first.IsCompleted);
   }finally{Pause.TrySetResult();Pause=null;}
   await first;
   Check("probe-reopens",LimitedUntil(url)<Now&&(await Task.WhenAll(Enumerable.Range(0,4).Select(_=>Download(ImageRel,null,default)))).Length==4);
   ObserveLimit(url,Busy("60"));Now+=60000;
   Pause=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
   var slow=Download(UiRel,null,default);
   ObserveLimit(url,Busy("300",503));Pause.TrySetResult();Pause=null;await slow;
   Check("old-success-cannot-remove-new-limit",LimitedUntil(url)==Now+300000&&await Blocked(ImageRel));
   Now+=300000;
   using(var cancel=new CancellationTokenSource()){
    Pause=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var aborted=Download(UiRel,null,cancel.Token);
    cancel.Cancel();
    try{await aborted;Check("abort-probe",false);}
    catch(OperationCanceledException){Check("abort-probe",LimitedUntil(url)==Now+30000);}
    finally{Pause.TrySetResult();Pause=null;}
   }
   Now+=30000;await Download(UiRel,null,default);
   Check("cancelled-probe-released",LimitedUntil(url)<Now);
   ObserveLimit(url,Busy("30"));Now+=30000;
   Response=k=>throw new TimeoutException("failed probe");
   try{await Download(UiRel,null,default);Check("probe-timeout",false);}
   catch(TimeoutException){Check("probe-timeout",LimitedUntil(url)==Now+30000);}
   finally{Response=null;}
   Now+=30000;Override=(k,b)=>Busy("120",503);
   try{await Download(UiRel,null,default);Check("probe-backoff-renewal",false);}
   catch(HttpRequestException){Check("probe-backoff-renewal",LimitedUntil(url)==Now+120000);}
   finally{Override=null;}
   foreach(bool story in new[]{true,false}){
    var slots=story?StoryRetries:ImageRetries;
    var path=story?"translations/ko/scenarios/slot.json":ImageRel;
    Source[path]=Png1;
    Limits.Clear();int held=-1,hits=0;
    Response=k=>{hits++;throw new IOException("first attempt");};
    AfterSlot=()=>{held=slots.CurrentCount;ObserveLimit(url,Busy("120"));};
    try{
     Check("slot-cooldown-"+story,await Blocked(path)&&held==1&&slots.CurrentCount==2&&hits==1);
     try{await Download(path,null,new CancellationToken(true));Check("slot-cancel-"+story,false);}
     catch(OperationCanceledException){Check("slot-cancel-"+story,slots.CurrentCount==2&&hits==1);}
    }finally{Response=null;AfterSlot=null;Limits.Clear();}
    using var cancel=new CancellationTokenSource();
    hits=0;
    Response=k=>{if(++hits==1)throw new IOException("first attempt");
     held=slots.CurrentCount;cancel.Cancel();cancel.Token.ThrowIfCancellationRequested();return Task.CompletedTask;};
    try{await Download(path,null,cancel.Token);Check("held-cancel-"+story,false);}
    catch(OperationCanceledException){Check("held-cancel-"+story,hits==2&&held==1&&slots.CurrentCount==2);}
    finally{Response=null;}
   }
  }
  static async Task DrawRetry(string root){
   Start("draw");Host("draw");Now=10000;
   var ko=Path.Combine(root,"translations/ko");
   var catalog=Display.Read("gacha",File.ReadAllBytes(Path.Combine(ko,"display/gacha.json")));
   var route=catalog.GetProperty("routes").EnumerateObject().First(p=>
       p.Value.TryGetProperty("replacement",out _) && p.Value.GetProperty("labels").GetArrayLength()>0);
   var url=route.Value.GetProperty("url").GetString();
   using var images=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(ko,"images.json")));
   var entry=images.RootElement.GetProperty("images").EnumerateObject().First(p=>
       p.Value.GetProperty("sha256").GetString()==route.Value.GetProperty("replacement").GetString());
   var bytes=File.ReadAllBytes(Path.Combine(ko,entry.Value.GetProperty("file").GetString()));
   Modify(ImageRel,bytes);
   Modify(Catalog,JsonSerializer.SerializeToUtf8Bytes(new{schema=1,images=new[]{new{
       kind="url",url,width=2000,height=720,file="images/test.png",sha256=Sha(bytes),bytes=bytes.Length}}}));
   Check("draw-start",await Sync());
   var before=Now;
   try {Display.Exercise(catalog,route,(label,pass)=>Check(label,pass));}
   finally {Now=before;}
   Check("draw-no-damage",!ImagePending&&!PlatePending);
  }
  static async Task Rc3(string root){
   Start("decode");Host("decode");Now=10000;RevisionId=1;
   var plate=Directory.GetFiles(Path.Combine(root,"translations/ko/display/gacha/plates"),"*.png").First();
   var bytes=File.ReadAllBytes(plate);var sha=Sha(bytes);
   var (w,h)=PngSize(bytes);
   var key=CheckedImages(Encoding.UTF8.GetString(Source[Catalog])).Single().Key;
   Check("decode-start",await Sync());
   File.WriteAllBytes(Png(sha),bytes);
   bool Image()=>ImagePatch.MatchedTexture(key,Sha(Png1))!=null;
   bool Plate()=>Display.PlateTexture(sha,bytes.Length,w,h)!=null;
   UnityEngine.ImageConversion.Mode="false";
   Check("decode-false",!Image()&&!ImagePending&&!PlatePending);
   Check("decode-changed-hash-independent",!ImagePatch.Decoder.Waiting(key,sha));
   UnityEngine.ImageConversion.Mode="throw";
   Check("plate-decode-exception",!Plate()&&!ImagePending&&!PlatePending);
   int calls=UnityEngine.ImageConversion.Calls;
   PngChecks=0;Now+=999;
   Check("decode-throttle",!Image()&&!Plate()&&UnityEngine.ImageConversion.Calls==calls);
   Check("decode-no-rehash",await Sync()&&PngChecks==0);
   Now++;
   UnityEngine.ImageConversion.Mode="dimensions";
   Check("decode-size",!Plate()&&!PlatePending&&UnityEngine.Object.Destroyed==3);
   UnityEngine.ImageConversion.Mode=null;
   Check("decode-same-key-recovered",Image()&&ImagePatch.Decoder.Deadline(key,Sha(Png1))==0);
   Now+=1999;Check("plate-second-backoff",!Plate());
   Now++;Check("plate-same-key-recovered",Plate());
   UnityEngine.ImageConversion.Mode="false";
   for(int n=0;n<7;n++){
    Check("plate-backoff-"+n,!Plate()&&Display.PlateDelay(sha)==Math.Min(30000,1000<<n));
    Now+=Math.Min(30000,1000<<n);
   }
   UnityEngine.ImageConversion.Mode=null;
   Check("plate-after-cap",Plate()&&!PlatePending);
   File.WriteAllBytes(Png(sha),new byte[]{1});
   try{Plate();Check("plate-file-damage",false);}
   catch(InvalidDataException){Check("plate-file-damage",PlatePending&&!ImagePending);}
   File.WriteAllBytes(Png(Sha(Png1)),new byte[]{1});
   Check("disk-damage-still-signals",ImagePatch.VerifiedPayload(key,Sha(Png1))==null&&ImagePending);
   Check("disk-repair-still-works",await Sync()&&Verified(Png(Sha(Png1)),Sha(Png1))&&!ImagePending);
   RevisionId=0;
   Start("rc3-fields");Host("fields");Check("fields-start",await Sync());
   var core=CoreRoot;var gacha=DisplayRoots["gacha"].dir;
   var data=File.ReadAllBytes(Path.Combine(root,Rel("gacha")));
   string Reason()=>JsonNode.Parse(File.ReadAllBytes(Path.Combine(RootDir,"translation-status.json")))["reason"]?.ToString();
   foreach(string fault in new[]{"short","url","revision","key","id","paths","method","capture","regex"}){
    Host("fields");
    var doc=JsonNode.Parse(data);
    var r=doc["routes"].AsObject().Select(p=>p.Value).First(v=>v["observedGpu"]!=null&&v["labels"].AsArray().Count>0);
    var ar=JsonNode.Parse(Source[CoreFiles[3]]);
    switch(fault){
     case "short":r["labels"][0]=new JsonArray(0,0,1,1);break;
     case "url":r["url"]=null;break;
     case "revision":r["revision"]=null;break;
     case "key":r["labels"][0][7]=null;break;
     case "id":ar[0]["id"]=123;break;
     case "paths":ar[0]["paths"]=new JsonArray(1);break;
     case "method":ar[0]["method"]=null;break;
     case "capture":ar[0]["method"]="UI";ar[0]["translate_captures"]=new JsonArray(0);break;
     case "regex":ar[0]["source_regex"]="[";break;
    }
    if(fault is "short" or "url" or "revision" or "key")Modify(Rel("gacha"),JsonSerializer.SerializeToUtf8Bytes(doc));
    else Modify(CoreFiles[3],JsonSerializer.SerializeToUtf8Bytes(ar));
    Check("invalid-field-"+fault,!await Sync()&&Reason()=="invalid"&&SyncCaption=="번역 자료 확인 필요"&&CoreRoot==core&&gacha==DisplayRoots["gacha"].dir);
   }
   Host("fields");Check("rc3-fields-recover",await Sync());
   foreach(string game in new[]{"lilyange","different",""}){
    var m=new JsonObject{["schema"]=2,["files"]=new JsonObject()};
    if(game!="")m["game"]=game;
    Source["manifest.json"]=JsonSerializer.SerializeToUtf8Bytes(m);
    Check("manifest-identity-"+game,!await Sync()&&Reason()==(game=="lilyange"?"schema":"invalid")&&CoreRoot==core);
   }
  }
  public static async Task<int> Main(string[] args){
   try {
    PrivacyAndConfig();await PlateAndObjectChecks(args[1]);
    await RepairChecks();await ProbeChecks();await Rc3(args[1]);await DrawRetry(args[1]);
    await Startup();await Generations();await Damage();await Interruptions();await Transfers();await Retry();
    await Boundaries();await Withdraw(args[1]);await Stability();await ReleaseChecks();await UpdateChecks();await ReuseChecks();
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
