using System;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace LilyMod
{
    // DMM's inquiry landing page is a separate Android Activity, outside Unity UI hooks.
    internal static class NativeUiPatch
    {
        private static AndroidJavaObject _loader, _bridgeClass;
        internal static void Apply(HarmonyLib.Harmony harmony)
        {
            try {
                harmony.Patch(AccessTools.Method(typeof(Il2Cpp.DMMSdkManager), "OpenMenuStoreInquiry"),
                    prefix:new HarmonyMethod(typeof(NativeUiPatch), nameof(BeforeInquiry)));
            } catch(Exception ex) { LilytransStore.Log?.Warning("[LILY-NATIVE] Hook unavailable: "+ex.Message); }
        }

        private static void BeforeInquiry()
        {
            if (!LilytransStore.Config.EnableUiTranslation) return;
            var handles=new List<AndroidJavaObject>();
            T Keep<T>(T value) where T:AndroidJavaObject { handles.Add(value); return value; }
            try {
                var player = Keep(new AndroidJavaClass("com.unity3d.player.UnityPlayer"));
                var activity = Keep(player.GetStatic<AndroidJavaObject>("currentActivity"));
                if (_bridgeClass == null) {
                    var dir = Keep(activity.Call<AndroidJavaObject>("getCodeCacheDir"));
                    string directory = dir.Call<string>("getAbsolutePath");
                    using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("LilyMod.native_ui.dex");
                    if(resource == null) return;
                    using var data = new MemoryStream(); resource.CopyTo(data);
                    string hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data.ToArray())).Substring(0,16);
                    string dex=Path.Combine(directory,"lily-native-ui-"+hash+".dex");
                    if (!File.Exists(dex)) File.WriteAllBytes(dex,data.ToArray());
                    var dexFile = Keep(new AndroidJavaObject("java.io.File", new Il2CppSystem.Object[]{(Il2CppSystem.String)dex}));
                    dexFile.Call<bool>("setReadOnly");
                    var parent=Keep(activity.Call<AndroidJavaObject>("getClassLoader"));
                    _loader = new AndroidJavaObject("dalvik.system.DexClassLoader", new Il2CppSystem.Object[]{
                        (Il2CppSystem.String)dex,(Il2CppSystem.String)directory,null,parent});
                    _bridgeClass=_loader.Call<AndroidJavaObject>("loadClass",new Il2CppSystem.Object[]{(Il2CppSystem.String)"kr.lilymod.NativeUiBridge"});
                }
                var map = new Dictionary<string,string>(StringComparer.Ordinal);
                foreach(string source in Sources)
                    if(LilytransStore.TryTranslateUi(source,out var ko))map[source]=ko;
                IntPtr json=AndroidJNI.NewStringUTF(JsonSerializer.Serialize(map));
                try {
                    IntPtr method=AndroidJNI.GetStaticMethodID(_bridgeClass.GetRawObject(),"install","(Landroid/app/Activity;Ljava/lang/String;)V");
                    AndroidJNI.CallStaticVoidMethod(_bridgeClass.GetRawObject(),method,
                        new Il2CppStructArray<jvalue>(new[]{new jvalue{l=activity.GetRawObject()},new jvalue{l=json}}));
                    if(AndroidJNI.ExceptionOccurred()!=IntPtr.Zero) { AndroidJNI.ExceptionDescribe();AndroidJNI.ExceptionClear();throw new Exception("Native inquiry initialization failed"); }
                } finally { AndroidJNI.DeleteLocalRef(json); }
                LilytransStore.Log?.Msg("[LILY-NATIVE] Inquiry landing translation armed ("+map.Count+" entries).");
            } catch(Exception ex) { LilytransStore.Log?.Warning("[LILY-NATIVE] Inquiry translation skipped: "+ex.Message); }
            finally { foreach(var handle in handles)handle.Dispose(); }
        }

        // Exact observed official text; translations remain in CDN authoring, not compiled here.
        internal static readonly string[] Sources = {
            "お問い合わせ", "お問い合わせへのご注意", "お問い合わせへ", "ご意見・ご要望へ", "不具合の報告へ",
            "特定商取引法に基づく表示", "GAMESチャットサポート", "よりご連絡ください。",
            "このゲーム「りりぃあんじぇ」に関する操作方法や不具合等のお問い合わせはこちらで承ります。",
            "※いただいたお問い合わせは通常ゲーム提供者より72時間以内に返信致します。",
            "※繁忙期、長期休業時期につきましてはご返信にお時間を頂く場合がございます。いただいた順にご返信致しますのでご了承いただけますと幸いです。",
            "コミュニティ機能やDMMポイントチャージに関するお問い合わせに関しましては、別途"
        };
    }
}
