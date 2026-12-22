using HarmonyLib;
using Il2CppFebucci.UI;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;
using Il2CppInterop.Runtime;
using System.Reflection;

namespace LilyMod;

public static class UiTextPatch
{
    internal sealed record Binding(Component Label,string Source,string Applied,string Route,long Edition,LabelSlots.Stamp Scope);
    static readonly Dictionary<int,Binding> Labels=new();
    internal static int Active => Labels.Count;
    internal static Binding Lookup(Component label,string shown)
    {
        if (!Labels.TryGetValue(label.GetInstanceID(),out var b)) return null;
        return b.Label!=null && b.Label==label && b.Applied==shown && ReferenceEquals(b.Scope,LabelSlots.Get(label)) ? b : null;
    }
    // A setter can call another setter, even for a different label. Only its own
    // translated argument is an echo. A newer write wins over an enclosing write.
    sealed class Write
    {
        internal Write Parent;
        internal Component Label;
        internal Binding Next;
        internal LabelSlots.Stamp Scope;
        internal string Output;
        internal bool Superseded,Protected,ProtectedHangul;
    }
    [ThreadStatic] static Write writing;

    public static void Apply(HarmonyLib.Harmony h)
    {
        void Hook(Func<MethodInfo> find,string name,bool enable=false)
        {
            try {
                var method=find() ?? throw new MissingMethodException();
                var patch=new HarmonyMethod(typeof(UiTextPatch),name);
                if (enable) h.Patch(method,postfix:patch);
                else h.Patch(method,prefix:patch,finalizer:new HarmonyMethod(typeof(UiTextPatch),nameof(Finish)));
            } catch(Exception e) { RuntimeModules.Miss(name,e); }
        }
        Hook(()=>AccessTools.PropertySetter(typeof(Text),"text"),nameof(Legacy));
        Hook(()=>AccessTools.Method(typeof(Text),"OnEnable"),nameof(LegacyEnabled),true);
        Hook(()=>AccessTools.PropertySetter(typeof(TMP_Text),"text"),nameof(Tmp));
        Hook(()=>AccessTools.Method(typeof(TextMeshProUGUI),"OnEnable"),nameof(TmpEnabled),true);
        foreach (var m in typeof(TMP_Text).GetMethods(BindingFlags.Public|BindingFlags.Instance)) {
            if (m.Name!="SetText") continue;
            var p=m.GetParameters();
            if (p.Length is 1 or 2 && p[0].ParameterType==typeof(string) &&
                (p.Length==1 || p[1].ParameterType==typeof(bool))) Hook(()=>m,nameof(Tmp));
        }
        Hook(()=>AccessTools.Method(typeof(TextAnimator_TMP),"SetTextToSource",[typeof(string)]),nameof(Animator));
    }

    // Only materialize known integer formats. Preserve the actual Japanese
    // values for language switches, never an unexpanded TMP placeholder.
    internal static void ApplyDays(HarmonyLib.Harmony h)
    {
        var method=AccessTools.Method(typeof(TMP_Text),"SetText",[typeof(string),typeof(float)]);
        if (method==null) throw new MissingMethodException();
        h.Patch(method,prefix:new HarmonyMethod(typeof(UiTextPatch),nameof(Days)),
            finalizer:new HarmonyMethod(typeof(UiTextPatch),nameof(Finish)));
        var pair=AccessTools.Method(typeof(TMP_Text),"SetText",[typeof(string),typeof(float),typeof(float)]);
        if(pair!=null) h.Patch(pair,prefix:new HarmonyMethod(typeof(UiTextPatch),nameof(Recovery)),
            finalizer:new HarmonyMethod(typeof(UiTextPatch),nameof(Finish)));
    }

    static bool Whole(float n)=>float.IsFinite(n) && n>=0 && n<=99999 && MathF.Truncate(n)==n;
    static void Recovery(TMP_Text __instance,ref string __0,float __1,float __2,out Write __state)
    {
        __state=null;
        try {
            if (__instance==null) return;
            if (__0 is not ("{0}個使用でスタミナを{1}回復" or "{0}個使用で挑戦回数を{1}回復") ||
                !Whole(__1) || !Whole(__2)) {
                if(Labels.ContainsKey(__instance.GetInstanceID()) || writing!=null)
                    __state=Push(__instance,null,null);
                return;
            }
            var value=string.Format(System.Globalization.CultureInfo.InvariantCulture,__0,(int)__1,(int)__2);
            Begin(__instance,ref value,"tmp-recovery",null,out __state);
            if (__state?.Next!=null) __0=value;
        } catch(Exception e) { RuntimeModules.Fault("tmp-recovery",e); }
    }

    static void Days(TMP_Text __instance,ref string __0,float __1,out Write __state)
    {
        __state=null;
        try {
            if (__instance==null) return;
            if (__0 is not ("あと{0}日" or "あと {0} 日" or "残り{0}日" or "{0}日" or
                "{0}回スキップします" or "スタミナを消費して{0}回スキップします" or
                "1個使用でスタミナを{0}回復" or "1個使用で挑戦回数を{0}回復") || !Whole(__1)) {
                // The game owns this fresh write even when no rule matches it.
                if (Labels.ContainsKey(__instance.GetInstanceID()) || writing!=null)
                    __state=Push(__instance,null,null);
                return;
            }
            string value=__0.Replace("{0}",((int)__1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            Begin(__instance,ref value,"tmp-days",null,out __state);
            if (__state?.Next!=null) __0=value;
        } catch(Exception e) { RuntimeModules.Fault("tmp-days",e); }
    }

    static bool PrivateValue(Component c,string value,bool allowCharacter)
        => PresentationRules.PrivateText(value,NaninovelPatch.GetCachedPlayerName()) &&
            !(allowCharacter && LabelSlots.Get(c) is { } stamp && LilytransStore.KnownCharacter(value,stamp.Slot));

    internal static bool Private(Component c,string value,bool allowCharacter=false)
    {
        if (c==null || PrivateValue(c,value,allowCharacter)) return true;
        // Non-generic IL2CPP calls include inactive fields. Do not cache a negative
        // result across reparenting of a pooled label.
        if (c.GetComponentInParent(Il2CppType.Of<InputField>(),true)!=null ||
            c.GetComponentInParent(Il2CppType.Of<TMP_InputField>(),true)!=null) return true;
        var t=c.transform;
        for (int i=0;t!=null && i<6;i++,t=t.parent)
            if (PresentationRules.NameField(t.name)) return true;
        return false;
    }

    internal static Func<Component,bool> StoryOwns;
    static bool Printer(Component c)
    {
        var name=c.GetIl2CppType()?.Name;
        return name!=null && (name.Contains("Revealable") || name.Contains("Backlog"));
    }

    static void Tmp(TMP_Text __instance,ref string __0,out Write __state)
        => Begin(__instance,ref __0,"tmp",null,out __state);
    static void Legacy(Text __instance,ref string __0,out Write __state)
        => Begin(__instance,ref __0,"legacy",__instance,out __state);
    static void Animator(TextAnimator_TMP __instance,ref string __0,out Write __state)
        => Begin(__instance,ref __0,"animator",null,out __state);

    static Write Push(Component label,string value,Binding next)
    {
        var scope=new Write { Parent=writing, Label=label, Output=value, Next=next, Scope=LabelSlots.Get(label) };
        writing=scope;
        return scope;
    }

    // Use the nearest known screen only for differing approved translations.
    static string OwnerEndpoint(Component label)
    {
        var node=label.transform;
        for(int i=0;node!=null && i<20;i++,node=node.parent) {
            string id=(node.name??"").Replace("_","").ToLowerInvariant();
            if(id.Contains("exchange"))return "/exchange_index";
            if(id.Contains("loginpass"))return "/loginpass_index";
            if(id.Contains("eventquestmain") || id.Contains("eventquestcanvas"))return "/event_quest_main_index";
            if(id.Contains("characanvas") || id.Contains("characterindex"))return "/character_index";
            if(id.Contains("gachatrade"))return "/gacha_trade";
            if(id.Contains("harvest"))return "/harvest";
            if(id.Contains("weekly"))return "/mission_index/weekly";
            if(id.Contains("missioncategory"))return "/mission_index/category";
            if(id.Contains("gachacanvas"))return "/gacha_index";
            if(id.Contains("missioncanvas") || id.Contains("missionwindow"))return "/mission_index";
            if(id.Contains("shopcanvas"))return "/shop_index";
            if(id.Contains("presentwindow") || id.Contains("presentcanvas"))return "/present_index";
            if(id.Contains("towerquest"))return "/tower_quest_main_index";
            if(id.Contains("plantcanvas"))return "/plant_index";
            if(id.Contains("randombox"))return "/random_box_content";
        }
        return null;
    }

    static Binding Translate(Component label,string source,string route)
    {
        if (!LilytransStore.Config.EnableUiTranslation || string.IsNullOrEmpty(source) ||
            source.Length>8192 || (LilytransStore.ContainsHangul(source) && !LilytransStore.ContainsJapanese(source))) return null;
        var scope=LabelSlots.Get(label);
        if(scope==null && LilytransStore.ContextLabel(source,label,OwnerEndpoint,out var context))
            return string.IsNullOrEmpty(context) ? null : new(label,source,context,route,LilytransStore.UiEdition,null);
        var slot=scope?.Slot ?? default;
        if(scope==null && source[0]=='[' && OwnerEndpoint(label)=="/gacha_index")
            slot=new Slot(Area.Gacha,Field.Title);
        return LilytransStore.ResolveDisplay(source,slot,out var ko,out long edition)
            && ko!=source && !string.IsNullOrEmpty(ko) ? new(label,source,ko,route,edition,scope) : null;
    }

    static void Begin(Component label,ref string value,string route,Text legacy,out Write state)
    {
        state=null;
        try {
            if (label==null) return;
            if (writing!=null && writing.Label==label && writing.Output==value) return;
            if (string.IsNullOrEmpty(value) || value.Length<=12 && value.All(c=>char.IsAsciiDigit(c) || c==' ')) {
                int id=label.GetInstanceID();
                if (Labels.ContainsKey(id) || writing!=null || legacy!=null && LegacyTypography.Owns(id))
                    state=Push(label,value,null);
                return;
            }
            if (StoryOwns?.Invoke(label)==true || Printer(label)) {
                state=Push(label,value,null);
                return;
            }
            if (Private(label,value,allowCharacter:true)) {
                // Keep user content out of bindings. Only the existing Korean
                // fallback is allowed for Hangul in editable legacy text.
                state=Push(label,null,null);
                state.ProtectedHangul=legacy!=null && LilytransStore.ContainsHangul(value);
                state.Protected=true;
                return;
            }
            var b=Translate(label,value,route);
            if (b!=null) value=b.Applied;
            state=Push(label,value,b);
        } catch (Exception e) { RuntimeModules.Fault("ui",e); }
    }

    static Exception Finish(Exception __exception,Write __state)
    {
        if (__state==null) return __exception;
        writing=__state.Parent;
        try {
            if (__exception!=null || __state.Superseded || __state.Label==null) return __exception;
            var label=__state.Label;
            if (!ReferenceEquals(__state.Scope,LabelSlots.Get(label))) return __exception;
            for (var p=writing;p!=null;p=p.Parent)
                if (p.Label==label) p.Superseded=true;
            int id=label.GetInstanceID();
            if (__state.Next!=null) Labels[id]=__state.Next;
            else Labels.Remove(id);
            if (label is Text t) LegacyTypography.Apply(t,__state.Output,__state.Protected,__state.ProtectedHangul);
        } catch (Exception e) { RuntimeModules.Fault("ui",e); }
        return __exception;
    }

    static void LegacyEnabled(Text __instance) => Refresh(__instance,__instance);
    static void TmpEnabled(TextMeshProUGUI __instance) => Refresh(__instance,null);
    static void Refresh(Component label,Text legacy)
    {
        try {
            if (label==null || StoryOwns?.Invoke(label)==true || Printer(label)) return;
            string shown=legacy!=null ? legacy.text : ((TMP_Text)label).text;
            int id=label.GetInstanceID();
            var prior=Lookup(label,shown);
            // A translated caption may equal the player's nickname. Its owned
            // source is what matters, while editable parents stay protected.
            if (string.IsNullOrEmpty(shown) || Private(label,prior==null ? shown : null,allowCharacter:true)) {
                Labels.Remove(id);
                if (legacy!=null) LegacyTypography.Apply(legacy,null,true,LilytransStore.ContainsHangul(shown));
                return;
            }
            // The cell may have been rebound before its new game value arrived.
            if (Labels.TryGetValue(id,out var old) && old.Label==label && old.Applied==shown &&
                !ReferenceEquals(old.Scope,LabelSlots.Get(label))) return;
            string source=prior?.Source ?? shown;
            bool nowPrivate=prior!=null && PrivateValue(label,source,allowCharacter:true);
            var b=nowPrivate ? null : Translate(label,source,prior?.Route ?? (legacy!=null?"legacy-enable":"tmp-enable"));
            string target=b?.Applied ?? source;
            var state=Push(label,target,b);
            state.Protected=nowPrivate;
            state.ProtectedHangul=nowPrivate && LilytransStore.ContainsHangul(target);
            try {
                if (target!=shown) {
                    if (legacy!=null) legacy.text=target;
                    else ((TMP_Text)label).text=target;
                }
            } catch (Exception e) { Finish(e,state); throw; }
            Finish(null,state);
        } catch(Exception e) { RuntimeModules.Fault("ui",e); }
    }

    internal static void Clear() { Labels.Clear(); LabelSlots.Clear(); }

    internal static void Prune()
    {
        foreach (var item in Labels.ToArray()) if (item.Value.Label==null) Labels.Remove(item.Key);
        LabelSlots.Prune();
        LegacyTypography.Prune();
    }

    internal static void RefreshLabels()
    {
        Prune();
        foreach(var t in UnityEngine.Object.FindObjectsOfType<TextMeshProUGUI>()) Refresh(t,null);
        foreach(var t in UnityEngine.Object.FindObjectsOfType<Text>()) Refresh(t,t);
    }
}
