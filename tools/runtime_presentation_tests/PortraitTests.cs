using System.Reflection;
using LilyMod;
using UnityEngine;
using UnityEngine.UI;

namespace UnityEngine { public static class Time { public static int frameCount; } }
namespace UnityEngine.UI {
    public class RawImage:Graphic { public object texture; }
    public class Image:Graphic { public object sprite; }
}
namespace Il2CppSystem { public delegate void Action(); }
namespace Il2Cpp {
    public class StoryCharaScrollNode {}
    public class CharaTableScrollNode {}
    public class TextureAssetsManager {
        public List<string> Loaded=new();
        public void Free(){}
        public void LoadTexture(GameObject g,string url,Il2CppSystem.Action callback,string dummy){
            Loaded.Add(url);
            callback?.Invoke();
        }
    }
}
static class PortraitTests
{
    internal static void Run(Action<bool,string> check)
    {
        var loader=new Il2Cpp.TextureAssetsManager();
        var bind=typeof(PortraitRequests).GetMethod("Bind",BindingFlags.NonPublic|BindingFlags.Static);
        int callbacks=0;
        bool RunNative(GameObject view,string path)=> (bool)bind.Invoke(null,
            [loader,view,path,(Il2CppSystem.Action)(()=>callbacks++),""]);
        var card=new GameObject { Id=1,View=new Image{ Parent=new Il2Cpp.CharaTableScrollNode() } };
        var other=new GameObject { Id=2,View=new RawImage() };
        bool enabled=LilytransStore.Config.EnableNetworkStabilityPatch;
        try {
            LilytransStore.Config.EnableNetworkStabilityPatch=true;
            check(RunNative(other,"chara1001_icon"),"non-list callback left to game");
            check(!RunNative(card,"chara1001_list") && !RunNative(card,"chara1002_list"),"queue recycled cell");
            PortraitRequests.Tick();
            check(loader.Loaded.Count==0,"allow retirement before dispatch");
            Time.frameCount++;
            PortraitRequests.Tick();
            check(loader.Loaded.SequenceEqual(["chara1002_list"]) && callbacks==1,"only latest binding runs");
            for(int n=3;n<=11;n++)
                RunNative(new GameObject{Id=n,View=new RawImage{Parent=new Il2Cpp.StoryCharaScrollNode()}},"chara"+n+"_icon");
            Time.frameCount++;
            PortraitRequests.Tick();
            check(loader.Loaded.Count==7 && callbacks==7,"six portrait starts per frame");
            PortraitRequests.Clear();
            Time.frameCount++;
            PortraitRequests.Tick();
            check(loader.Loaded.Count==7,"no old dispatch after screen release");
        } finally {
            LilytransStore.Config.EnableNetworkStabilityPatch=enabled;
            PortraitRequests.Clear();
        }
    }
}
