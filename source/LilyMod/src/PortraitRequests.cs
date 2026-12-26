using HarmonyLib;
using Il2Cpp;
using UnityEngine;
using UnityEngine.UI;

namespace LilyMod;

// TextureAssetsManager is separate from the Addressables WebRequestQueue.
// Story lists create two sets of cells and retire the first set immediately.
// Wait for that retirement, then ask the game to load only surviving bindings.
// Never schedule or complete a screen-level request here.
internal static class PortraitRequests
{
    sealed record Job(TextureAssetsManager Manager,GameObject Target,UnityEngine.UI.Graphic View,
        string Url,string Dummy,int Frame,Il2CppSystem.Action Complete);
    static readonly Dictionary<int,Job> Latest=new();
    static readonly Queue<(int Id,Job Item)> Pending=new();
    static readonly Queue<(int Id,Job Item,long Due)> Checks=new();
    static Job sending;
    static int skipped,issued,retried,discardChecks;
    internal static void Apply(HarmonyLib.Harmony h)
    {
        var type=typeof(TextureAssetsManager);
        h.Patch(AccessTools.DeclaredMethod(type,"Free"),prefix:new HarmonyMethod(typeof(PortraitRequests),nameof(Clear)));
        h.Patch(AccessTools.DeclaredMethod(type,"LoadTexture",[typeof(GameObject),typeof(string),typeof(Il2CppSystem.Action),typeof(string)]),
            prefix:new HarmonyMethod(typeof(PortraitRequests),nameof(Bind)));
    }
    internal static void Clear()
    {
        Latest.Clear();
        Pending.Clear();
        Checks.Clear();
        skipped=issued=retried=discardChecks=0;
    }
    static bool Bind(TextureAssetsManager __instance,GameObject __0,string __1,Il2CppSystem.Action __2,string __3)
    {
        try {
            if(__0==null)return true;
            if(sending!=null && sending.Target==__0 && sending.Url==__1)return true;
            int id=__0.GetInstanceID();
            Latest.Remove(id);
            if(!LilytransStore.Config.EnableNetworkStabilityPatch || !AssetReadiness.Portrait(__1))return true;
            UnityEngine.UI.Graphic view=__0.GetComponent<RawImage>();
            if(view==null)view=__0.GetComponent<UnityEngine.UI.Image>();
            if(view==null || Latest.Count>=256)return true;
            if(view.GetComponentInParent<StoryCharaScrollNode>(true)==null &&
               view.GetComponentInParent<CharaTableScrollNode>(true)==null)return true;
            var job=new Job(__instance,__0,view,__1,__3,Time.frameCount,__2);
            Latest[id]=job;
            Pending.Enqueue((id,job));
            return false;
        } catch(Exception e){RuntimeModules.Fault("portrait-bind",e);return true;}
    }
    static bool Dispatch(int id,Job job,bool retry,long now)
    {
        if(!Latest.TryGetValue(id,out var current) || !ReferenceEquals(current,job)){skipped++;return false;}
        Latest.Remove(id);
        bool dispatched=false;
        try {
            if(job.Manager==null || job.Target==null || job.View==null){skipped++;return false;}
            if(retry) {
                if(!LilytransStore.Config.EnableNetworkStabilityPatch || !job.View.isActiveAndEnabled || (job.View is RawImage raw ?
                    raw.texture!=null : ((UnityEngine.UI.Image)job.View).sprite!=null))return false;
                retried++;
            } else {
                issued++;
                // Deliver the original request even if the switch changed while queued.
                // Never schedule an extra load or repeat a game callback when disabled.
                if(LilytransStore.Config.EnableNetworkStabilityPatch) {
                    var check=job with { Complete=null };
                    Latest[id]=check;
                    Checks.Enqueue((id,check,now+8000));
                }
            }
            sending=job;
            dispatched=true;
            job.Manager.LoadTexture(job.Target,job.Url,job.Complete,job.Dummy);
        } catch(Exception e){RuntimeModules.Fault("portrait-load",e);}
        finally{sending=null;}
        return dispatched;
    }
    internal static void Tick()=>Drain(Environment.TickCount64);
    internal static void Drain(long now)
    {
        if(Pending.Count==0 && Checks.Count==0)return;
        int budget=6;
        int skippedThisFrame=0;
        const int MaxSkipsPerFrame=32;
        // Remember the disabled prefix across frames so toggling back on cannot revive retries.
        if(!LilytransStore.Config.EnableNetworkStabilityPatch)discardChecks=Checks.Count;
        while(discardChecks>0 && skippedThisFrame<MaxSkipsPerFrame && Checks.TryDequeue(out var old)) {
            discardChecks--;
            skippedThisFrame++;
            if(Latest.TryGetValue(old.Id,out var active) && ReferenceEquals(old.Item,active))
                Latest.Remove(old.Id);
        }
        int frame=Time.frameCount;
        while(budget>0 && skippedThisFrame<MaxSkipsPerFrame && Pending.TryPeek(out var next) && next.Item.Frame!=frame) {
            Pending.Dequeue();
            if(Dispatch(next.Id,next.Item,false,now))budget--;
            else skippedThisFrame++;
            if(Pending.Count==0 && LilytransStore.Config.EnableDebugLog)
                LilyModCore.Log?.Msg($"[LILY-NET] Portraits issued={issued}, stale={skipped}, retried={retried}");
        }
        while(budget>0 && skippedThisFrame<MaxSkipsPerFrame && Checks.TryPeek(out var check) && check.Due<=now) {
            Checks.Dequeue();
            if(Dispatch(check.Id,check.Item,true,now))budget--;
            else skippedThisFrame++;
        }
    }
}
