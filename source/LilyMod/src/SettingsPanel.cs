using System.Text.Json;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppNaninovel;
using Il2CppNaninovel.UI;
using UnityEngine;
using UnityEngine.UI;

namespace LilyMod;

internal static partial class SettingsPanel
{
    static GameSettingsPreviewPrinter sample;
    static GameSettingsMenu story;
    static TabView tab;
    static bool android;
    static string source,applied;
    static bool visible;
    static Il2Cpp.SettingWindowContent home;
    static DialogueEdit edit;
    static DialogueOptions saved,session;
    static string request;
    static int ticks;
    sealed class FontPending : InvalidOperationException { public FontPending():base("Missing UI font"){} }
    static int fontWait;
    internal static bool Editing=>edit!=null;
    internal static void Apply(HarmonyLib.Harmony h)
    {
        saved=DialogueOptions.From(LilytransStore.Config);
        try {
            h.Patch(AccessTools.DeclaredMethod(typeof(GameSettingsReturnButton),"Awake"),
                postfix:new HarmonyMethod(typeof(SettingsPanel),nameof(BindStory)));
        }catch(Exception e){RuntimeModules.Miss("settings-menu",e);}
        foreach(string name in new[]{"Show","StartPrinting"})
            try {
                h.Patch(AccessTools.Method(typeof(GameSettingsPreviewPrinter),name),
                    postfix:new HarmonyMethod(typeof(SettingsPanel),nameof(Attach)));
            }catch(Exception e){RuntimeModules.Miss(name,e);}
        foreach(string name in new[]{"show","ButtonClose","HideMenu"})
            try {
                h.Patch(AccessTools.DeclaredMethod(typeof(Il2Cpp.SettingWindowContent),name),
                    postfix:new HarmonyMethod(typeof(SettingsPanel),name=="show"?nameof(HomeOpened):nameof(HomeClosed)));
            }catch(Exception e){RuntimeModules.Miss(name,e);}
    }
    static void BindStory(GameSettingsReturnButton __instance)
    {
        try {
            var candidate=__instance.GetComponentInParent<GameSettingsMenu>();
            if(candidate!=null && candidate.transform.Find("NavigationPanel")!=null)story=candidate;
        }catch(Exception e){ RuntimeModules.Fault("settings-menu",e); }
    }
    static void HomeOpened(Il2Cpp.SettingWindowContent __instance)=>home=__instance;
    static void HomeClosed(Il2Cpp.SettingWindowContent __instance)
    {
        if(home==__instance)home=null;
    }
    static void Attach(GameSettingsPreviewPrinter __instance)
    {
        try {
            sample=__instance;
            if(story==null)story=sample.GetComponentInParent<GameSettingsMenu>();
            RefreshSample();
        } catch(Exception e){ RuntimeModules.Fault("settings-button",e); }
    }
    static void RefreshSample()
    {
        if(sample==null || sample.RevealableText==null)return;
        var view=sample.RevealableText;
        var text=view.Text;
        if(string.IsNullOrEmpty(text))return;
        if(text!=applied)source=text;
        string target=!LilytransStore.OriginalUi && LilytransStore.TryTranslateUi(source,out var ko)?ko:source;
        if(string.IsNullOrEmpty(target))return;
        if(text!=target) {
            float progress=view.RevealProgress;
            view.Text=target;
            view.RevealProgress=progress;
        }
        applied=target;
    }
    static void CloseView()
    {
        fontWait=0;
        var old=tab;
        tab=null;
        visible=false;
        try {old?.Dispose();}
        finally {
            if(android)NativeUiPatch.Settings("button-hide");
            android=false;
            Cancel();
        }
    }
    static void Fallback(Exception e)
    {
        CloseView();
        LilyModCore.Log?.Warning("[LILY-SETTINGS] Android fallback "+e);
        visible=android=true;
        NativeUiPatch.Settings("button-show");
    }
    static DialogueEdit BeginEdit()
    {
        if(!Editing && LilytransStore.TryReloadConfigIfChanged())Reloaded();
        return edit??=new DialogueEdit(Path.Combine(LilytransStore.RootDir,"config.json"),LilytransStore.Config);
    }
    static void Open()
    {
        if(request!=null || !visible)return;
        try {
            BeginEdit();
            request=Guid.NewGuid().ToString("N");
            if(!NativeUiPatch.Settings(request+"|"+JsonSerializer.Serialize(edit.Draft)))Cancel();
        }catch(Exception e){Failed(e);}
    }
    internal static void Reloaded()
    {
        saved=DialogueOptions.From(LilytransStore.Config);
        session?.Apply(LilytransStore.Config);
        Refresh();
    }
    static void Refresh()
    {
        LilytransStore.PendingUiReload=true;
        LegacyTypography.ForgetMisses();
        DialogueVisualPatch.ApplyAllTracked();
        RefreshSample();
    }
    static void Cancel()
    {
        if(request!=null)NativeUiPatch.Settings("close");
        request=null;
        if(edit==null)return;
        edit.Cancel(LilytransStore.Config);
        edit=null;
        Refresh();
    }
    static void Failed(Exception e)
    {
        RuntimeModules.Fault("settings-edit",e);
        Cancel();
        NativeUiPatch.Settings("!설정을 변경하지 못해 이전 값으로 복원했습니다.");
    }
    internal static void Tick()
    {
        if(++ticks%3!=0 || story==null && sample==null && home==null && !visible)return;
        try {
            bool inHome=home!=null && home.isActiveAndEnabled && (home.root==null || home.root.activeInHierarchy);
            bool inStory=!inHome && story!=null && story.isActiveAndEnabled && story.Visible && story.Opacity>0.001f;
            var view=story==null && sample!=null ? sample.revealableText : null;
            bool shown=inHome || inStory || (view!=null && view.isActiveAndEnabled && view.canvasRenderer.GetInheritedAlpha()>0.001f);
            // A rapid OK can hide the game panel before Unity polls a confirmed Android result.
            if(!shown && request!=null) {
                try { Handle(NativeUiPatch.ReadSettings()); }
                finally { CloseView(); }
                return;
            }
            if(!shown) {fontWait=0;if(visible)CloseView();return;}
            var owner=inHome?home.transform:inStory?story.transform:null;
            if(tab!=null && !tab.BelongsTo(owner))CloseView();
            if(!visible) {
                try {
                    tab=new TabView();
                    tab.Mount(owner,inStory);
                    fontWait=0;
                    visible=true;
                } catch(FontPending) when (++fontWait<=12) {
                    // The window can precede the first usable face. Mount has created no controls yet.
                    tab.Dispose();
                    tab=null;
                    if(fontWait==1 || fontWait==10)LegacyTypography.ForgetMisses();
                    return;
                } catch(Exception e) { Fallback(e); }
            }
            if(tab!=null) {
                try {tab.Poll();}
                catch(Exception e){Fallback(e);}
                return;
            }
            if(request==null && Editing && !Application.isFocused) {Cancel();return;}
            Handle(NativeUiPatch.ReadSettings());
        }catch(Exception e){Failed(e);}
    }
    static void Handle(string msg)
    {
            if(msg=="open" && request==null) { Open();return; }
            if(request==null)return;
            if(msg==null)return;
            var fields=msg.Split('|',3);
            if(fields[0]!=request)return;
            request=null;
            if(fields.Length!=3 || fields[1] is not ("0" or "1" or "2")) {Cancel();return;}
            var options=JsonSerializer.Deserialize<DialogueOptions>(fields[2],new JsonSerializerOptions {
                RespectRequiredConstructorParameters=true });
            ApplyOptions(options,fields[1][0]-'0');
            if(fields[1]=="0") {
                NativeUiPatch.Settings("!미리보기 중 · 설정을 닫으면 원래대로 돌아갑니다.");
            } else {
                bool persist=fields[1]=="2";
                NativeUiPatch.Settings(persist?"!번역 설정을 저장했습니다.":"!이번 실행에만 적용했습니다.");
            }
    }
    static void ApplyOptions(DialogueOptions options,int scope)
    {
        var item=BeginEdit();
        item.Preview(options,LilytransStore.Config);
        if(scope!=0) {
            bool persist=scope==2;
            item.Accept(LilytransStore.Config,persist,saved);
            if(persist)saved=options;
            session=persist?null:options;
            edit=null;
        }
        Refresh();
    }
    internal static void Stop()
    {
        CloseView();
        story=null;
        home=null;
        sample=null;
        source=applied=null;
        if(session!=null)saved?.Apply(LilytransStore.Config);
        session=null;
    }
}
