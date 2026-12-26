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
        const string path="ArenaCanvas/parent/Battle_Start_UI/Battle_Start_Text_Sen";
        check(PresentationRules.SharedBattleStart(path,"Battle_Start_Text_Sen",4)
            && !PresentationRules.SharedBattleStart(path,"Battle_Start_Text_Sen",1)
            && !PresentationRules.SharedBattleStart(path,"Battle_Start_Text_Kai",4)
            && !PresentationRules.SharedBattleStart("Other/"+path,"Battle_Start_Text_Sen",4),
            "shared battle sequence restricted to canonical four-piece bindings");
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
            check(!RunNative(card,"chara1001_list"),"old binding queued before live disable");
            LilytransStore.Config.EnableNetworkStabilityPatch=false;
            check(RunNative(card,"chara1002_list"),"new native binding bypasses disabled patch");
            Time.frameCount++;
            PortraitRequests.Tick();
            check(loader.Loaded.Count==7 && callbacks==7,"disabled native rebind retires old request and callback");
            LilytransStore.Config.EnableNetworkStabilityPatch=true;
            RunNative(card,"chara1003_list");
            Time.frameCount++;
            PortraitRequests.Drain(0);
            LilytransStore.Config.EnableNetworkStabilityPatch=false;
            PortraitRequests.Drain(8000);
            check(loader.Loaded.Count==8 && callbacks==8,"disabled retry cannot reload a blank portrait");
            LilytransStore.Config.EnableNetworkStabilityPatch=true;
            RunNative(card,"chara1004_list");
            Time.frameCount++;
            LilytransStore.Config.EnableNetworkStabilityPatch=false;
            PortraitRequests.Drain(9000);
            LilytransStore.Config.EnableNetworkStabilityPatch=true;
            PortraitRequests.Drain(17000);
            check(loader.Loaded.Count==9 && callbacks==9,"deliver pending native call once without arming retry");
            RunNative(card,"chara1005_list");
            Time.frameCount++;
            PortraitRequests.Drain(18000);
            check(RunNative(card,"other_asset"),"nonportrait rebind stays native");
            PortraitRequests.Drain(26000);
            check(loader.Loaded.Count==10 && callbacks==10,"nonportrait rebind retires pending retry");
            RunNative(card,"chara1006_list");
            Time.frameCount++;
            PortraitRequests.Drain(27000);
            PortraitRequests.Drain(34999);
            check(loader.Loaded.Count==11 && callbacks==11,"no early retry");
            PortraitRequests.Drain(35000);
            PortraitRequests.Drain(43000);
            check(loader.Loaded.Count==12 && callbacks==11,"retry exactly once without repeating callback");
            RunNative(card,"chara1007_list");
            Time.frameCount++;
            PortraitRequests.Drain(44000);
            LilytransStore.Config.EnableNetworkStabilityPatch=false;
            PortraitRequests.Drain(44001);
            LilytransStore.Config.EnableNetworkStabilityPatch=true;
            PortraitRequests.Drain(52000);
            check(loader.Loaded.Count==13 && callbacks==12,"short disable cancels future retry");

            PortraitRequests.Clear();
            loader.Loaded.Clear();
            var cells=Enumerable.Range(3,5).Select(id=>new GameObject {
                Id=id,View=new RawImage{Parent=new Il2Cpp.StoryCharaScrollNode()}
            }).ToArray();
            for(int n=0;n<10;n++)RunNative(card,$"chara{1100+n}_list");
            RunNative(card,"chara1110_list");
            foreach(var cell in cells)RunNative(cell,$"chara{1200+cell.Id}_icon");
            Time.frameCount++;
            PortraitRequests.Drain(53000);
            check(loader.Loaded.SequenceEqual(["chara1110_list","chara1203_icon","chara1204_icon",
                "chara1205_icon","chara1206_icon","chara1207_icon"]),
                "ten stale bindings leave all six live dispatches available in one frame");

            PortraitRequests.Clear();
            loader.Loaded.Clear();
            for(int frame=0;frame<53;frame++) {
                foreach(var cell in cells)RunNative(cell,$"chara{2000+frame*5+cell.Id}_icon");
                Time.frameCount++;
                PortraitRequests.Drain(54000+frame*16);
            }
            check(loader.Loaded.Count==265 && !RunNative(card,"chara3000_list"),
                "superseded checks on five recycled cells do not trip the 256 binding cap");
        } finally {
            LilytransStore.Config.EnableNetworkStabilityPatch=enabled;
            PortraitRequests.Clear();
        }
    }
}
