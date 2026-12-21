using UnityEngine;

namespace Il2CppNaninovel.UI
{
    internal sealed class GameSettingsMenu
    {
        public Transform transform=new();
        public bool isActiveAndEnabled=true,Visible=true;
        public float Opacity=1;
    }
    internal sealed class GameSettingsReturnButton
    {
        public GameSettingsMenu Menu { get; init; }
        public void Awake() {}
        public T GetComponentInParent<T>() where T:class => Menu as T;
    }
    internal static class MenuLookup
    {
        public static Transform Find(this Transform owner,string name)=>name=="NavigationPanel"?owner:null;
        public static T GetComponentInParent<T>(this GameSettingsPreviewPrinter sample) where T:class => null;
    }
}

namespace LilyMod
{
    // No Unity renderer in PC tests. Existing Android dialog checks run with mounting unavailable.
    internal static class TabProbe
    {
        internal static bool Available {get;set;}
        internal static bool FailPoll {get;set;}
        internal static Transform Owner {get;set;}
        internal static bool IsStory {get;set;}
        internal static int Mounted {get;set;}
        internal static int Disposed {get;set;}
        internal static int Attempts {get;set;}
        internal static int PendingFonts {get;set;}
        internal static void Apply(DialogueOptions options,int scope)=>SettingsPanel.TestChoice(options,scope);
    }

    internal static partial class SettingsPanel
    {
        internal static void TestChoice(DialogueOptions options,int scope)
        {
            if (tab==null || TabProbe.Owner==null) throw new InvalidOperationException("No active tab");
            ApplyOptions(options,scope);
        }
        private sealed class TabView
        {
            Transform root;
            public void Mount(Transform owner,bool inStory)
            {
                TabProbe.Attempts++;
                if(TabProbe.PendingFonts>0){TabProbe.PendingFonts--;throw new FontPending();}
                if (owner==null || !TabProbe.Available) throw new InvalidOperationException("Test host unavailable");
                if (TabProbe.Owner!=null) throw new InvalidOperationException("Duplicate tab");
                TabProbe.Owner=root=owner;
                TabProbe.IsStory=inStory;
                TabProbe.Mounted++;
            }
            public bool BelongsTo(Transform owner)=>owner==root;
            public void Poll()
            {
                if (TabProbe.FailPoll) throw new InvalidOperationException("Test host unavailable during update");
            }
            public void Dispose()
            {
                if (root==null) return;
                TabProbe.Disposed++;
                TabProbe.Owner=root=null;
            }
        }
    }
}
