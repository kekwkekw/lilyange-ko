using System.Reflection;
using UnityEngine;
namespace HarmonyLib {
 public class Harmony(string name) {
    public static HashSet<string> RolledBack=new();
    public List<MethodInfo> Hooks=new();
    public void Patch(MethodInfo m,HarmonyMethod prefix=null,HarmonyMethod postfix=null,HarmonyMethod finalizer=null)=>Hooks.Add(m);
    public IEnumerable<MethodInfo> GetPatchedMethods()=>Hooks;
    public void UnpatchSelf()=>RolledBack.Add(name);
 }
 public class HarmonyMethod { public HarmonyMethod(Type t,string name){} }
 public class AccessTools {
    public static MethodInfo DeclaredMethod(Type t,string name)=>t.GetMethod(name);
    public static MethodInfo DeclaredMethod(Type t,string name,Type[] args)=>t.GetMethod(name,args);
    public static MethodInfo PropertySetter(Type t,string name)=>t.GetProperty(name)?.SetMethod;
    public static MethodInfo Method(Type t,string name,Type[] args=null)=>t.GetMethod(name,args??[]);
 }
}
namespace Il2CppInterop.Runtime { public class Il2CppType { public static Type Of<T>()=>typeof(T); } }
namespace Il2CppFebucci.UI { public class TextAnimator_TMP:Component {public void SetTextToSource(string v){} } }
namespace Il2CppTMPro {
 public class TMP_InputField:Component {}
 public class TMP_Text:Component { public string text{get;set;} public void SetText(string v,bool b){} }
 public class TextMeshProUGUI:TMP_Text { public void OnEnable(){} }
}
namespace UnityEngine {
 public class Object {public static void Destroy(object o){} public static T[] FindObjectsOfType<T>()=>[];}
 public class Component:Object {
    public int Id=1;
    public Component[] Children=[];
    public T[] GetComponentsInChildren<T>(bool inactive)=>Children.OfType<T>().ToArray();
    public int GetInstanceID()=>Id;
    public string name=>transform.name;
    public Transform transform=new();
    public Type Input;
    public Component GetComponentInParent(Type type,bool inactive)=>type==Input && inactive ? this:null;
    public Type GetIl2CppType()=>GetType();
 }
 public class Transform { public Transform parent; public bool IsChildOf(Transform t)=>this==t || parent?.IsChildOf(t)==true;public string name="ButtonLabel"; }
 public enum VerticalWrapMode { Truncate, Overflow }
 public enum FontStyle { Normal,Bold,Italic,BoldAndItalic }
 public enum HideFlags { HideAndDontSave }
 public class Font(string family,bool hangul) {
    public bool Destroyed;
    public static bool operator ==(Font a,Font b) => ReferenceEquals(a,b) ||
        ReferenceEquals(a,null) && b.Destroyed || ReferenceEquals(b,null) && a.Destroyed;
    public static bool operator !=(Font a,Font b)=>!(a==b);
    public override bool Equals(object obj)=>ReferenceEquals(this,obj);
    public override int GetHashCode()=>base.GetHashCode();
    public string name=family;
    public HideFlags hideFlags;
    public bool HasCharacter(char c)=>hangul;
 }
}
namespace UnityEngine.UI {
 public class Text:Component {public VerticalWrapMode verticalOverflow=VerticalWrapMode.Truncate;public Font font=new("MPLUSRounded1c-Bold",false);public FontStyle fontStyle;public int fontSize=20; public string text{get;set;} public void OnEnable(){} }
 public class InputField:Component {}
}
namespace MelonLoader { public class MelonLogger { public class Instance {public void Msg(string s){} public void Warning(string s){} public void Error(string s){} } } }
namespace MelonLoader.Utils { public static class MelonEnvironment { public static string UserDataDirectory=Path.Combine(Path.GetTempPath(),"lily-test-"+Guid.NewGuid().ToString("N")); } }
namespace LilyMod {
 internal static class FontPatch {
    internal static UnityEngine.Font TryBundledFace(string name)=>null;
    public static Font KoreanOsFont=new("Noto",true);
    public static bool IsInitialized=true;
    public static Font TryCreateFontFromPath(string path)=>new(Path.GetFileNameWithoutExtension(path),true);
    public static void Detach(){}
 }
 internal static class NaninovelPatch { public static string Name=""; public static string GetCachedPlayerName()=>Name; }
 internal static class NativeUiPatch {
    public static string Last,Response;
    public static bool Settings(string text){Last=text;return true;}
    public static string ReadSettings()=>Response;
     internal static void SyncState(string state) {} }
 internal static class LilyModCore { internal const string ModVersion="offline"; public static MelonLoader.MelonLogger.Instance Log=new(); }
 public class ImageEntry { public string File,Sha256; public int Width, Height, Bytes; }
 public static class ImagePatch {
    public static bool LoadFromDisk(string s)=>false;
    internal static ImageEntry ParseEntry(string keyHint, System.Text.Json.JsonElement el) => throw new NotSupportedException();
    internal static bool LoadFromDisk(string koDir, string catalogHash, List<ImageEntry> preloaded) => false;
    public static List<ImageEntry> ParseCatalog(string json)=>throw new NotSupportedException();
 }
 internal static class Display {
    internal static System.Text.Json.JsonElement Read(string name, byte[] bytes) => default;
 }
 public static partial class LilytransStore {
    private static readonly Dictionary<string, (string dir, System.Text.Json.JsonElement data)> DisplayRoots = new();
    private static string Rel(string name) => "translations/ko/display/" + name + ".json";
    private static bool EnabledDisplay(System.Text.Json.JsonElement data) => false;
    private static void RestoreDisplay(bool local) {}
    private static Task<string> StageDisplay(Dictionary<string,string> files,CancellationToken token,Action<Exception> recordFailure)=>Task.FromResult("");
    internal static void TestSetPending(string key,bool pending) {
        if(pending) { _scenarios.TryRemove(key,out _); _scenarioFetching.TryAdd(key,1); }
        else { _scenarioFetching.TryRemove(key,out _); PreloadScenario(key,true); }
    }
    internal static void TestLoad(string root)=>LoadCoreFromDir(root);
    internal static void TestFragment(StorySpot spot,string raw,string translated) {
        var parts=_scenarios.GetOrAdd(spot.Script,_=>new());
        parts[$"{spot.Line}:{spot.Inline}"]=new(){TextKo=translated,GuardSha256=Sha256Hex(raw)};
    }
    internal static string TestPublicUi(string key)=>_ui.GetValueOrDefault(key.Replace("\r\n","\n"));
    internal static void SetTestTranslation(string key,string label) {if(label==null)_ui.Remove(key);else _ui[key]=label;_edition++;}
 }
}
