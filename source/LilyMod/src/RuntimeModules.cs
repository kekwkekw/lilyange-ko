using HarmonyLib;
using System.Text.Json;

namespace LilyMod;

// Status describes patch registration, never in-game coverage.
internal static class RuntimeModules
{
    internal sealed record Registration(string state,int installed,int expectedMinimum,string[] hooks,string[] issues);
    static readonly Dictionary<string,Registration> Modules=new();
    static readonly List<HarmonyLib.Harmony> Owners=new();
    static readonly HashSet<string> Faults=new();
    static List<string> issues;
    static bool dirty=true;
    static string last;
    internal static bool Registered(string key) => Modules.TryGetValue(key,out var item) && item.state=="registered";
    internal static void Changed() => dirty=true;
    internal static void Miss(string hook,Exception error) => issues?.Add(hook+"."+error.GetType().Name);
    internal static void Fault(string area,Exception error)
    {
        if (Faults.Add(area+"."+error.GetType().Name)) dirty=true;
    }

    internal static void Start(string area,int expected,Action<HarmonyLib.Harmony> apply,bool enabled=true, string[] required=null)
    {
        var hooks=Array.Empty<string>();
        var state="disabled";
        var notes=new List<string>();
        HarmonyLib.Harmony owner=null;
        issues=notes;
        try {
            if (enabled) {
                owner=new HarmonyLib.Harmony("kr.lilymod.android."+area);
                Owners.Add(owner);
                apply(owner);
                hooks=owner.GetPatchedMethods().Select(m=>m.DeclaringType?.Name+"."+m.Name).Order().ToArray();
                if (required!=null)
                    foreach (var target in required)
                        if (!hooks.Contains(target)) notes.Add("missing."+target);
                state=hooks.Length==0 ? "unavailable" : hooks.Length<expected || notes.Count>0 ? "partial" : "registered";
                if (hooks.Length<expected) notes.Add("missing-targets");
            }
        } catch(Exception e) {
            notes.Add(e.GetType().Name);
            state="failed";
            if(owner!=null) try { owner.UnpatchSelf(); }
                catch(Exception cleanup) { notes.Add("cleanup."+cleanup.GetType().Name);state="cleanup-failed"; }
        } finally {
            issues=null;
            Modules[area]=new(state,hooks.Length,expected,hooks,notes.ToArray());
            dirty=true;
            LilyModCore.Log?.Msg($"[LILY-MODULE] {area} {state} hooks={hooks.Length} min={expected}");
        }
    }

    internal static void Save()
    {
        try {
            string key=LilytransStore.UiEdition+"|"+FontPatch.IsInitialized+"|"+LilytransStore.Config.LegacyFontMode+"|"+LilytransStore.Config.DisplayLanguage;
            if (!dirty && last==key) return;
            LilytransStore.AtomicWriteBytes(Path.Combine(LilytransStore.RootDir,"runtime-status.json"),
                JsonSerializer.SerializeToUtf8Bytes(new {
                    schema=1, version=LilyModCore.ModVersion, utc=DateTime.UtcNow, coreReady=LilytransStore.CoreReady,
                    edition=LilytransStore.UiEdition, modules=Modules, faults=Faults.ToArray(),
                    language=LilytransStore.Config.DisplayLanguage,presentationAreas=LilytransStore.PresentationAreas.ToString(),
                    fontMode=LilytransStore.Config.LegacyFontMode, tmpReady=FontPatch.IsInitialized,
                    legacyFonts=LegacyTypography.Status, labelsAtSnapshot=UiTextPatch.Active, leasesAtSnapshot=LegacyTypography.Active
                }));
            dirty=false;
            last=key;
        } catch(Exception e) { Fault("status",e); }
    }

    internal static void Stop()
    {
        foreach (var owner in Owners.AsEnumerable().Reverse())
            try { owner.UnpatchSelf(); } catch (Exception e) { Fault("stop",e); }
        Owners.Clear();
        LilytransStore.PresentationAreas=Area.None;
        UiTextPatch.Clear();
        LegacyTypography.Restore();
        FontPatch.Detach();
    }
}
