using HarmonyLib;
using Il2Cpp;
using UnityEngine;
using System.Reflection;
using Closure=Il2CppSystem.Object;

namespace LilyMod;

// In these index coroutines the first wait joins the API model and decorative
// background. Never finish a data request ourselves or modify the game's counter.
internal static class StoryBackground
{
    sealed record Route(PropertyInfo Wait,PropertyInfo Owner,Func<bool> Populated);
    sealed record Pending(Closure Request,Route Route,long Since,int Character);
    static readonly Dictionary<Type,Route> Routes=new();
    static readonly Dictionary<Type,Pending> PendingByType=new();
    static readonly Dictionary<Type,Closure> Deferred=new();
    internal static void Clear(){Routes.Clear();PendingByType.Clear();Deferred.Clear();}
    static bool CharacterReady()
    {
        var list=StoryCharaStoryCanvasManager.chara_list;
        var map=StoryCharaStoryCanvasManager.charastory_list;
        if(list==null || map==null || list.Count==0)return false;
        for(int i=0;i<list.Count;i++) {
            var row=list[i];
            if(row==null || row.story==null || !map.ContainsKey(row.m_character_id))return false;
        }
        return true;
    }
    internal static void Apply(HarmonyLib.Harmony h)
    {
        // Discover the closure by signature rather than assuming a generated class number.
        void Register(Type canvas,int condition,Func<bool> ready) {
            const string name="_story_index_coroutine_b__";
            try {
                var type=canvas.GetNestedTypes(AccessTools.all).Single(t=>
                    t.GetProperty("wait")?.PropertyType==typeof(int) &&
                    t.GetProperty("__4__this")?.PropertyType==canvas &&
                    t.GetMethod(name+"0",[typeof(Texture)])!=null &&
                    t.GetMethod(name+"1",[typeof(ResponseObjects)])!=null &&
                    t.GetMethod(name+condition,Type.EmptyTypes)?.ReturnType==typeof(bool) &&
                    t.GetMethod(name+(condition+1),Type.EmptyTypes)?.ReturnType==typeof(bool));
                Routes[type]=new(type.GetProperty("wait"),type.GetProperty("__4__this"),ready);
                h.Patch(type.GetMethod(name+"1"),postfix:new HarmonyMethod(typeof(StoryBackground),nameof(Received)));
                h.Patch(type.GetMethod(name+(condition+1)),postfix:new HarmonyMethod(typeof(StoryBackground),nameof(Finish)));
                h.Patch(type.GetMethod(name+condition),postfix:new HarmonyMethod(typeof(StoryBackground),nameof(Waiting)));
            } catch(Exception ex) {RuntimeModules.Miss(canvas.Name,ex);}
        }
        Register(typeof(StoryCharaStoryCanvasManager),2,CharacterReady);
        Register(typeof(CharaStoryCanvasManager),2,()=>CharaStoryCanvasManager.chara_list?.Count>0);
        Register(typeof(MainStoryCanvasManager),2,()=>MainStoryCanvasManager.chapter_list?.Count>0 &&
            MainStoryCanvasManager.story_list?.Count>0);
        Register(typeof(EventStoryCanvasManager),3,()=>EventStoryCanvasManager.story_canvas?.eventchapter_list?.Count>0);
    }
    static int Selected()=>StoryCharaStoryCanvasManager.nowCharacterId;
    static bool Current(Pending p)
        => p.Route.Owner.GetValue(p.Request) is MonoBehaviour owner && owner!=null && owner.isActiveAndEnabled &&
           (p.Route.Owner.PropertyType!=typeof(StoryCharaStoryCanvasManager) || p.Character==Selected());
    static void Received(Closure __instance,ResponseObjects __0)
    {
        try {
            var type=__instance.GetType();
            PendingByType.Remove(type);
            Deferred.Remove(type);
            if(!LilytransStore.Config.EnableNetworkStabilityPatch || __0==null || !Routes.TryGetValue(type,out var route) ||
               (int)route.Wait.GetValue(__instance)!=1)return;
            PendingByType[type]=new(__instance,route,Environment.TickCount64,Selected());
        } catch(Exception e){RuntimeModules.Fault("story-background-data",e);}
    }
    static void Finish(Closure __instance,ref bool __result)
    {
        if(Deferred.Count==0)return;
        try {
            var type=__instance.GetType();
            if(!Deferred.TryGetValue(type,out var request) || request.Pointer!=__instance.Pointer)return;
            var route=Routes[type];
            // The game can select the base costume between these two waits.
            if(!__result && (int)route.Wait.GetValue(request)==1 &&
                route.Owner.GetValue(request) is MonoBehaviour owner && owner!=null && owner.isActiveAndEnabled)
                __result=true;
            if(__result)Deferred.Remove(type);
        } catch(Exception e){RuntimeModules.Fault("story-background-finish",e);}
    }
    static void Waiting(Closure __instance,ref bool __result)
    {
        if(PendingByType.Count==0)return;
        try {
            var type=__instance.GetType();
            if(!PendingByType.TryGetValue(type,out var p) || p.Request.Pointer!=__instance.Pointer)return;
            // Cancel an uncommitted shortcut. A wait already handed to Finish
            // must still be paired with the original coroutine.
            if(__result || !LilytransStore.Config.EnableNetworkStabilityPatch){PendingByType.Remove(type);return;}
            long elapsed=Environment.TickCount64-p.Since;
            if(elapsed<AssetReadiness.BackgroundGraceMs)return;
            PendingByType.Remove(type);
            if(!AssetReadiness.BackgroundOnly(elapsed,(int)p.Route.Wait.GetValue(__instance),Current(p),p.Route.Populated()))return;
            Deferred[type]=__instance;
            __result=true;
            LilyModCore.Log?.Warning("[LILY-NET] Deferred slow background in "+p.Route.Owner.PropertyType.Name);
        } catch(Exception e){RuntimeModules.Fault("story-background-wait",e);}
    }
}
