using HarmonyLib;
using Il2CppNaninovel;
using Il2CppNaninovel.UI;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LilyMod;

internal static class StoryViews
{
    sealed record Printer(RevealableTextPrinterPanel Panel,StoryText Text,string Shown);
    sealed record Label(Component Owner,Component View,StoryText Text,string Shown,string Role);
    static readonly Dictionary<int,Printer> printers=new();
    static readonly Dictionary<int,Label> labels=new();
    static readonly Dictionary<int,(BacklogMessage Cell,StoryText Text)> messages=new();
    static StoryPart current;
    static readonly List<StoryPart> inline=new();
    static RevealableTextPrinterPanel inlinePanel;
    static long turn;
    static int retry,refresh,revision;
    static bool bound;
    internal static bool PanelHook {get;private set;}
    static string Player=>NaninovelPatch.GetCachedPlayerName();

    internal static void Apply(HarmonyLib.Harmony h)
    {
        bool Hook(Type type,string name,string post,string pre=null)
        {
            try {
                var method=AccessTools.Method(type,name) ?? throw new MissingMethodException();
                h.Patch(method,prefix:pre==null?null:new HarmonyMethod(typeof(StoryViews),pre),
                    postfix:post==null?null:new HarmonyMethod(typeof(StoryViews),post));
                return true;
            }catch(Exception e){RuntimeModules.Miss(name,e);return false;}
        }
        PanelHook=Hook(typeof(RevealableTextPrinterPanel),"set_PrintedText",nameof(Printed),nameof(Printing));
        Hook(typeof(RevealableTextPrinterPanel),"SetAuthorNameText",nameof(Author));
        Hook(typeof(BacklogMessage),"Initialize",nameof(Initialized),nameof(ResetCell));
        Hook(typeof(BacklogMessage),"Append",nameof(Appended));
        Hook(typeof(BacklogMessage),"SetMessage",nameof(MessageChanged));
        Hook(typeof(BacklogMessage),"SetAuthor",nameof(BackAuthor));
        Hook(typeof(BacklogPanel),"AddChoice",nameof(ChoiceHistory));
        Hook(typeof(ChoiceHandlerButton),"Initialize",nameof(Choice));
        Hook(typeof(BacklogPanel),"AppendMessage",nameof(PanelAppend));
        Hook(typeof(BacklogPanel),"AddMessage",nameof(PanelMessage));
        UiTextPatch.StoryOwns=Owns;
    }
    internal static void Begin(StorySpot spot,string raw,string template=null)
    {
        turn++;
        if(current==null || !spot.Valid || !current.Spot.Valid || spot.Script!=current.Spot.Script ||
            spot.Line!=current.Spot.Line || spot.Inline<=current.Spot.Inline || inline.Count>=32) {
            inline.Clear();
            inlinePanel=null;
        }
        current=new(raw,spot,Player,"line",template);
        inline.Add(current);
        retry=0;
        bound=false;
        if(spot.Valid && LilytransStore.Config.EnableScenarioTranslation)LilytransStore.PreloadScenario(spot.Script);
    }
    static void Printing(RevealableTextPrinterPanel __instance,ref string __0,out StoryText __state)
    {
        __state=null;
        try {
            int id=__instance.GetInstanceID();
            printers.Remove(id,out var prev);
            if(current==null || string.IsNullOrEmpty(__0))return;
            if(prev?.Panel!=__instance)prev=null;
            if(prev!=null && prev.Text.Parts.LastOrDefault(p=>p.Kind=="line")?.Spot.Script!=current.Spot.Script)prev=null;
            var text=StoryText.Join(turn,prev?.Text,prev?.Shown,__0,current);
            bool samePanel=ReferenceEquals(inlinePanel,null) || inlinePanel==__instance;
            if(text==null && samePanel) {
                if(prev!=null && (prev.Text.Turn==turn || inline.Count>1 && prev.Text.Turn==turn-1))
                    text=prev.Text.Reprint(prev.Shown,__0);
                text??=StoryText.Rebuild(turn,inline,__0);
            }
            if(text==null)return;
            if(samePanel)inlinePanel=__instance;
            string next=text.Render();
            __state=text;
            __0=next;
        }catch(Exception e){RuntimeModules.Fault("story-bind",e);}
    }
    static void Printed(RevealableTextPrinterPanel __instance,string __0,StoryText __state)
    {
        try {
            if(__state==null || __state.Turn!=turn || __instance.RevealableText?.Text!=__0)return;
            printers[__instance.GetInstanceID()]=new(__instance,__state,__0);
            bound=true;
        }catch(Exception e){RuntimeModules.Fault("story-bound",e);}
    }
    static bool Owns(Component label)
    {
        int id=label.GetInstanceID();
        if(!labels.TryGetValue(id,out var entry) || entry.View!=label)return false;
        return entry.Owner!=null && label.transform.IsChildOf(entry.Owner.transform);
    }
    static string Read(Component c)=>c is Text t?t.text:((TMP_Text)c).text;
    static void Paint(int id,Label item)
    {
        if(item.View==null || !Owns(item.View) || Read(item.View)!=item.Shown) {labels.Remove(id);return;}
        string target=item.Text.Render();
        if(target!=item.Shown) {
            if(item.View is Text t)t.text=target;
            else ((TMP_Text)item.View).text=target;
            if(labels.TryGetValue(id,out var now) && ReferenceEquals(item,now))
                labels[id]=item with { Shown=target };
        }
        if(item.View is Text legacy)LegacyTypography.Apply(legacy,target);
    }
    static void Bind(Component owner,StoryText text,string role)
    {
        if(owner==null || text==null || string.IsNullOrEmpty(text.Source))return;
        string raw=text.Source;
        void Match(Component view)
        {
            if(view==null)return;
            int id=view.GetInstanceID();
            string seen=Read(view);
            labels.TryGetValue(id,out var prior);
            if(prior?.Owner==owner && prior.Role!=role && prior.Shown==seen)return;
            if(seen!=raw && UiTextPatch.Lookup(view,seen)?.Source!=raw &&
                !(prior?.Owner==owner && prior.Role==role && prior.Shown==seen && prior.Text.Source==raw))return;
            var entry=new Label(owner,view,text,seen,role);
            labels[id]=entry;
            Paint(id,entry);
        }
        foreach(var t in owner.GetComponentsInChildren<Text>(true))Match(t);
        foreach(var t in owner.GetComponentsInChildren<TextMeshProUGUI>(true))Match(t);
    }
    static void Safe(Action action)
    {
        try{action();}catch(Exception e){RuntimeModules.Fault("story-labels",e);}
    }
    static StoryText Single(string raw,string kind)=>new(0,[new(raw,default,Player,kind)]);
    static void Author(RevealableTextPrinterPanel __instance,string __0)=>Safe(()=>{
        var author=__instance.AuthorNamePanel;
        if(author!=null)Bind(author,Single(__0,"name"),"name");
    });
    static void BackAuthor(BacklogMessage __instance,string __0)=>Safe(()=>Bind(__instance,Single(__0,"name"),"name"));
    static void Choice(ChoiceHandlerButton __instance,ChoiceState __0)=>Safe(()=>{
        string raw=__0.Summary;
        Bind(__instance,Single(raw,"choice"),"choice");
    });
    static void ChoiceHistory(BacklogPanel __instance,
        Il2CppSystem.Collections.Generic.List<Il2CppSystem.Tuple<string,bool>> __0)=>Safe(()=>{
        var cell=__instance.LastMessage;
        if(cell==null || !__instance.AddChoices || __0==null || __0.Count==0)return;
        var raw=new List<string>();
        for(int i=0;i<__0.Count;i++)raw.Add(__0[i].Item1);
        var text=StoryText.Choices(cell.Message,raw,Player);
        if(text!=null)Remember(cell,text);
    });
    static StorySpot Spot(PlaybackSpot s)=>new(s.ScriptName,s.LineIndex,s.InlineIndex);
    static void ResetCell(BacklogMessage __instance)=>Safe(()=>{
        messages.Remove(__instance.GetInstanceID());
        foreach(var pair in labels.Where(x=>x.Value.Owner==__instance).ToArray())labels.Remove(pair.Key);
    });
    static void Remember(BacklogMessage cell,StoryText text)
    {
        messages[cell.GetInstanceID()]=(cell,text);
        Bind(cell,text,"message");
    }
    static void Initialized(BacklogMessage __instance,string __0,string __1,PlaybackSpot __3)=>Safe(()=>{
        Body(__instance,__0,Spot(__3));
        Bind(__instance,Single(__1,"name"),"name");
    });
    static StoryPart BacklogPart(string raw,StorySpot spot) =>
        current!=null && current.Source==raw && (!spot.Valid || spot==current.Spot)
            ? current : new(raw,spot,Player,"line");
    static void Body(BacklogMessage cell,string raw,StorySpot spot)
    {
        if(string.IsNullOrEmpty(raw))return;
        Remember(cell,new(0,[BacklogPart(raw,spot)]));
    }
    static void MessageChanged(BacklogMessage __instance,string __0)=>Safe(()=>{
        if(messages.TryGetValue(__instance.GetInstanceID(),out var prior) && prior.Cell==__instance &&
            __0!=null && __0.StartsWith(prior.Text.Source,StringComparison.Ordinal)) {
            if(__0==prior.Text.Source) Bind(__instance,prior.Text,"message");
            return; // Append postfix owns the newly added suffix.
        }
        Body(__instance,__0,Spot(__instance.rollbackSpot));
    });
    static void PanelMessage(BacklogPanel __instance,string __0,Il2CppSystem.Nullable<PlaybackSpot> __3)=>Safe(()=>{
        var cell=__instance.LastMessage;
        if(cell!=null && cell.Message==__0 && __3!=null && __3.HasValue)Body(cell,__0,Spot(__3.Value));
    });
    static void Extend(BacklogMessage cell,string suffix,StorySpot spot)
    {
        if(cell==null || string.IsNullOrEmpty(suffix))return;
        messages.TryGetValue(cell.GetInstanceID(),out var prev);
        if(prev.Cell!=cell)return;
        if(prev.Text.Source==cell.Message) {
            var parts=prev.Text.Parts;
            if(spot.Valid && parts.Length>1 && parts[^1].Source==suffix && parts[^1].Spot!=spot)
                Remember(cell,new(0,[..parts[..^1],BacklogPart(suffix,spot)]));
            return;
        }
        var joined=StoryText.Join(0,prev.Text,null,cell.Message,BacklogPart(suffix,spot));
        if(joined!=null)Remember(cell,joined);
    }
    static void Appended(BacklogMessage __instance,string __0)=>Safe(()=>Extend(__instance,__0,
        current?.Source==__0?current.Spot:default));
    static void PanelAppend(BacklogPanel __instance,string __0,Il2CppSystem.Nullable<PlaybackSpot> __2)
        =>Safe(()=>Extend(__instance.LastMessage,__0,__2!=null && __2.HasValue ? Spot(__2.Value) : default));

    internal static void Tick(bool changed)
    {
        int version=LilytransStore.StoryRevision;
        if(changed || version!=revision) {
            revision=version;
            refresh=1;
            foreach(var pair in labels.ToArray())Safe(()=>Paint(pair.Key,pair.Value));
        }
        if(bound && ++retry>=300) {
            retry=0;
            if(current?.Spot.Valid==true && !LilytransStore.OriginalUi && LilytransStore.Config.EnableScenarioTranslation)
                LilytransStore.PreloadScenario(current.Spot.Script,true);
        }
        if(refresh<=0 || --refresh!=0)return;
        foreach(var pair in printers.ToArray())Safe(()=>{
            var item=pair.Value;
            var panel=item.Panel;
            if(panel==null || item.Text.Turn!=turn) {printers.Remove(pair.Key);return;}
            var view=panel.RevealableText;
            if(view==null || view.Text!=item.Shown) {printers.Remove(pair.Key);return;}
            if(!panel.isActiveAndEnabled) {refresh=30;return;}
            if(!item.Text.Live(turn,view.Text,item.Shown,view.Revealing,view.RevealProgress)) {refresh=6;return;}
            var target=item.Text.Render();
            if(target==item.Shown)return;
            if(item.Text.Turn!=turn || view.Text!=item.Shown)return;
            // No command execution, input replay, actor mutation, or backlog insertion.
            view.Text=target;
            view.RevealProgress=1f;
            if(turn==item.Text.Turn) printers[pair.Key]=item with {Shown=target};
        });
    }
    internal static void Prune()
    {
        foreach(var pair in labels.ToArray())if(pair.Value.View==null || !Owns(pair.Value.View))labels.Remove(pair.Key);
        foreach(var pair in printers.ToArray())if(pair.Value.Panel==null)printers.Remove(pair.Key);
        foreach(var pair in messages.ToArray())if(pair.Value.Cell==null)messages.Remove(pair.Key);
    }
    internal static void Clear()
    {
        UiTextPatch.StoryOwns=null;
        inline.Clear();inlinePanel=null;
        turn++;current=null;bound=false;printers.Clear();labels.Clear();messages.Clear();
    }
}
