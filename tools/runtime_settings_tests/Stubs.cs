namespace HarmonyLib {
    class Harmony {public void Patch(object m,object postfix){}}
    class HarmonyMethod {public HarmonyMethod(Type t,string s){}}
    class AccessTools {public static object Method(Type t,string s)=>null; public static object DeclaredMethod(Type t,string s)=>null;}
}
namespace Il2CppInterop.Runtime {}
namespace UnityEngine.UI {}
namespace UnityEngine {
    static class Application {public static bool isFocused=true;}
    public class Transform {}
}
namespace Il2Cpp {
    class SettingWindowContent {
        public bool isActiveAndEnabled=true;
        public SettingWindowContent root=>this;
        public bool activeInHierarchy=>true;
        public UnityEngine.Transform transform=new();
    }
}
namespace Il2CppNaninovel {
    class GameSettingsPreviewPrinter {
        public GameSettingsPreviewPrinter RevealableText=>this; public GameSettingsPreviewPrinter revealableText=>this;
        public string Text{get;set;} public float RevealProgress{get;set;} public bool isActiveAndEnabled=>true;
        public GameSettingsPreviewPrinter canvasRenderer=>this;public float GetInheritedAlpha()=>1;
    }
}
namespace LilyMod {
    static class LilyModCore {
        public class Logger { public void Warning(string message){} }
        public static readonly Logger Log=new();
    }
    class LilyModConfig {
        public string DisplayLanguage="ko",LegacyFontMode="auto";
        public float DialogueWindowAlpha=-1,DialogueAuthorNameAlpha=-1,ReadabilityAlphaThreshold=.85f;
        public bool EnableTextReadability=true;
    }
    static class LilytransStore {
        public static LilyModConfig Config=new();
        public static string RootDir=Path.Combine(Path.GetTempPath(),"lily-"+Guid.NewGuid().ToString("N"));
        public static bool OriginalUi=>Config.DisplayLanguage=="ja";
        public static bool TryTranslateUi(string s,out string ko){ko=s;return false;}
        static DateTime lastWriteUtc;
        public static void MarkConfigSaved(string path)=>lastWriteUtc=File.GetLastWriteTimeUtc(path);
        public static bool TryReloadConfigIfChanged(){
            var stamp=File.GetLastWriteTimeUtc(Path.Combine(RootDir,"config.json"));
            if(stamp<=lastWriteUtc)return false;
            lastWriteUtc=stamp;
            return true;
        }
        public static bool RejectWrites,PendingUiReload;
        public static void AtomicWriteBytes(string file,byte[] data){
            if(RejectWrites)throw new IOException("simulated full disk");
            File.WriteAllBytes(file,data);
        }
        public static bool Verified(string path,string hash)=>File.Exists(path) && hash==Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
    }
    static class NativeUiPatch {
        internal static string Last,Response;
        public static bool Settings(string s){Last=s;return true;}
        public static string ReadSettings(){var s=Response;Response=null;return s;}
    }
    static class RuntimeModules {public static void Fault(string m,Exception e){} public static void Miss(string m,Exception e){}}
    static class LegacyTypography {public static void ForgetMisses(){}}
    static class DialogueVisualPatch {public static int Refreshes;public static void ApplyAllTracked()=>Refreshes++;}
}
