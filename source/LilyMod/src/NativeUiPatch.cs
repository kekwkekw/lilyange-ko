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
        private static IntPtr _bridgeClass;
        internal static void Apply(HarmonyLib.Harmony harmony)
        {
            try {
                harmony.Patch(AccessTools.Method(typeof(Il2Cpp.DMMSdkManager), "OpenMenuStoreInquiry"),
                    prefix:new HarmonyMethod(typeof(NativeUiPatch), nameof(BeforeInquiry)));
            } catch(Exception ex) { LilytransStore.Log?.Warning("[LILY-NATIVE] Hook unavailable: "+ex.Message); }
        }

        private static void Check(string operation)
        {
            if(AndroidJNI.ExceptionOccurred()==IntPtr.Zero)return;
            AndroidJNI.ExceptionDescribe(); AndroidJNI.ExceptionClear();
            throw new Exception("JNI failed: "+operation);
        }
        private static Il2CppStructArray<jvalue> Args(params IntPtr[] values)
        {
            var args=new jvalue[values.Length];
            for(int i=0;i<values.Length;i++)args[i]=new jvalue{l=values[i]};
            return new Il2CppStructArray<jvalue>(args);
        }
        private static IntPtr CallObject(IntPtr obj,string name,string sig,params IntPtr[] values)
        {
            IntPtr cls=AndroidJNI.GetObjectClass(obj);Check(name+" class");
            IntPtr method=AndroidJNI.GetMethodID(cls,name,sig);Check(name+" method");
            var value=AndroidJNI.CallObjectMethod(obj,method,Args(values));Check(name);
            return value;
        }
        private static volatile string _cdn="pending";
        private static string _sent;
        private static string _init;
        private static int _retry, _failures;
        internal static void SyncState(string value) => _cdn=value switch {
            "current"=>"current","local"=>"local","images disabled"=>"disabled","started"=>"pending",_=>"deferred"
        };
        internal static void Initialized(bool success)
        {
            _init=success?"ready":"failed";
            TickReceipt();
        }
        internal static void TickReceipt()
        {
            if(_init==null || _sent==_cdn || _failures>=3 || _retry-->0)return;
            var current=_cdn;
            try {
                string module=typeof(LilyModCore).Module.ModuleVersionId.ToString("D");
                if(InvokeBridge(LilyModCore.ModVersion+"|"+module+"|"+_init+"|"+current)) {
                    _sent=current;
                    return;
                }
            } catch { }
            _failures++;
            _retry=180;
        }
        private static void BeforeInquiry()
        {
            if(!LilytransStore.OriginalUi && LilytransStore.Config.EnableUiTranslation) InvokeBridge(null);
        }
        internal static bool Settings(string request)=>InvokeBridge(null,request);
        internal static string ReadSettings()
        {
            if(_bridgeClass==IntPtr.Zero)throw new InvalidOperationException();
            if(AndroidJNI.PushLocalFrame(4)!=0)throw new InvalidOperationException();
            try {
                var method=AndroidJNI.GetStaticMethodID(_bridgeClass,"takeSettings","()Ljava/lang/String;");Check("settings getter");
                var ret=AndroidJNI.CallStaticObjectMethod(_bridgeClass,method,Args());Check("settings result");
                if(ret==IntPtr.Zero)return null;
                var text=AndroidJNI.GetStringUTFChars(ret);Check("settings decode");
                return text;
            }finally{AndroidJNI.PopLocalFrame(IntPtr.Zero);}
        }
        private static bool InvokeBridge(string receipt,string settings=null)
        {
            bool frame=false;
            try {
                // Raw JNI avoids AndroidJavaObject generic methods stripped from this IL2CPP build.
                if(AndroidJNI.PushLocalFrame(48)!=0)throw new Exception("JNI local frame unavailable");
                frame=true;
                var player=AndroidJNI.FindClass("com/unity3d/player/UnityPlayer");Check("UnityPlayer");
                var field=AndroidJNI.GetStaticFieldID(player,"currentActivity","Landroid/app/Activity;");Check("currentActivity field");
                var activity=AndroidJNI.GetStaticObjectField(player,field);Check("currentActivity");
                if(activity==IntPtr.Zero)throw new Exception("Unity Activity unavailable");
                if(_bridgeClass==IntPtr.Zero) {
                    var dir=CallObject(activity,"getCodeCacheDir","()Ljava/io/File;");
                    var path=CallObject(dir,"getAbsolutePath","()Ljava/lang/String;");
                    string directory=AndroidJNI.GetStringUTFChars(path);Check("cache path");
                    using var resource=Assembly.GetExecutingAssembly().GetManifestResourceStream("LilyMod.native_ui.dex");
                    if(resource==null)return false;
                    using var data=new MemoryStream();resource.CopyTo(data);
                    string dex=NativeUiCache.Install(directory,data.ToArray());
                    var dexString=AndroidJNI.NewStringUTF(dex);Check("dex string");
                    var fileClass=AndroidJNI.FindClass("java/io/File");Check("File class");
                    var fileCtor=AndroidJNI.GetMethodID(fileClass,"<init>","(Ljava/lang/String;)V");Check("File ctor");
                    var file=AndroidJNI.NewObject(fileClass,fileCtor,Args(dexString));Check("File instance");
                    var ro=AndroidJNI.GetMethodID(fileClass,"setReadOnly","()Z");Check("setReadOnly method");
                    AndroidJNI.CallBooleanMethod(file,ro,Args());Check("setReadOnly");
                    var parent=CallObject(activity,"getClassLoader","()Ljava/lang/ClassLoader;");
                    var loaderClass=AndroidJNI.FindClass("dalvik/system/DexClassLoader");Check("DexClassLoader");
                    var ctor=AndroidJNI.GetMethodID(loaderClass,"<init>","(Ljava/lang/String;Ljava/lang/String;Ljava/lang/String;Ljava/lang/ClassLoader;)V");Check("loader ctor");
                    var loader=AndroidJNI.NewObject(loaderClass,ctor,Args(dexString,path,IntPtr.Zero,parent));Check("loader instance");
                    var name=AndroidJNI.NewStringUTF("kr.lilymod.NativeUiBridge");Check("bridge name");
                    var cls=CallObject(loader,"loadClass","(Ljava/lang/String;)Ljava/lang/Class;",name);
                    _bridgeClass=AndroidJNI.NewGlobalRef(cls);Check("bridge global reference");
                }
                if(receipt!=null || settings!=null) {
                    var text=AndroidJNI.NewStringUTF(receipt ?? settings);Check("receipt");
                    var fn=AndroidJNI.GetStaticMethodID(_bridgeClass,settings==null?"report":"settings","(Landroid/app/Activity;Ljava/lang/String;)V");Check("report method");
                    AndroidJNI.CallStaticVoidMethod(_bridgeClass,fn,Args(activity,text));Check("report");
                    return true;
                }
                var map=new Dictionary<string,string>(StringComparer.Ordinal);
                foreach(string source in Sources)
                    if(LilytransStore.TryTranslateUi(source,out var ko))map[source]=ko;
                var json=AndroidJNI.NewStringUTF(JsonSerializer.Serialize(map));Check("translation JSON");
                var install=AndroidJNI.GetStaticMethodID(_bridgeClass,"install","(Landroid/app/Activity;Ljava/lang/String;)V");Check("install method");
                AndroidJNI.CallStaticVoidMethod(_bridgeClass,install,Args(activity,json));Check("install");
                LilytransStore.Log?.Msg("[LILY-NATIVE] Inquiry landing translation armed ("+map.Count+" entries).");
                return true;
            } catch(Exception ex) { LilytransStore.Log?.Warning("[LILY-NATIVE] Bridge unavailable: "+ex.Message); return false; }
            finally { if(frame)AndroidJNI.PopLocalFrame(IntPtr.Zero); }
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
