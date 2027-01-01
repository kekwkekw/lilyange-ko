// Exercise the actual Draw, Match, ClearArt and replacement decoder. Only the
// GPU fingerprint, label painting and Unity scene are supplied by this host.
using System.Text.Json;
using UnityEngine;
using Object=UnityEngine.Object;

namespace LilyMod;
internal static partial class Display {
    record struct Vector2(float x,float y) {
        internal static Vector2 zero=>default;
        internal static Vector2 one=>new(1,1);
    }
    record struct Rect(float width,float height);
    class Sprite {
        internal string name;
        internal Texture2D texture;
        internal Rect rect;
        internal Vector2 pivot;
        internal float pixelsPerUnit;
        internal static Sprite Create(Texture2D t,Rect r,Vector2 p,float u) =>
            new(){texture=t,rect=r,pivot=p,pixelsPerUnit=u};
    }
    class GameObject {
        internal bool activeInHierarchy=true;
        internal void SetActive(bool active)=>activeInHierarchy=active;
        internal T AddComponent<T>() where T:new()=>new();
    }
    class CanvasGroup {
        internal float alpha;
        internal bool blocksRaycasts,interactable;
    }
    class RectTransform { internal GameObject gameObject=new(); }
    class Image {
        internal GameObject gameObject=new();
        internal Sprite sprite,m_OverrideSprite;
        internal Sprite overrideSprite {get=>m_OverrideSprite; set=>m_OverrideSprite=value;}
        internal T GetComponentInParent<T>()=>default;
        internal RectTransform rectTransform=new();
        internal Image color=>this;
        internal float a=>1;
        internal Image canvasRenderer=>this;
        internal float GetAlpha()=>1;
    }
    class GachaCanvasManager {
        internal Image Image_GachaImage;
        internal int id;
        internal int GetSelectGachaId()=>id;
    }
    static class Time { internal static float unscaledTime=>FakeHttp.Now/1000f; }
    static class Application { internal static string persistentDataPath=>LilytransStore.RootDir; }
    static string fingerprint;
    static string Fingerprint(Texture2D tex)=>fingerprint;
    static JsonElement gacha;
    static bool CaptureGpu=>false;
    static void RecordVisible(int id,string key)=>throw new NotSupportedException();
    static void Info(string message){}
    static RectTransform Child(RectTransform parent,string name,Vector2 min,Vector2 max)=>new();
    static bool Label(RectTransform layer,JsonElement label)=>true;

    // REAL_DRAW

    internal static void Exercise(JsonElement catalog, JsonProperty route, Action<string,bool> check) {
        gacha=catalog;
        fingerprint=route.Name;
        var img=new Image { sprite=Sprite.Create(new Texture2D(2000,720,TextureFormat.RGBA32,false),
                                               new(2000,720),default,100) };
        manager=new(){Image_GachaImage=img,id=route.Value.GetProperty("id").GetInt32()};
        var count=ImageConversion.Calls;
        try {
            ImageConversion.Mode="false";
            Draw();
            check("draw-failed-original",img.overrideSprite==null && art==null &&
                  ImageConversion.Calls==count+1 && retryDecodeAt==FakeHttp.Now+1000);
            ImageConversion.Mode=null;
            FakeHttp.Now+=999;
            Draw();
            check("draw-wait",img.overrideSprite==null && art==null && ImageConversion.Calls==count+1);
            FakeHttp.Now++;
            Draw();
            check("draw-recovered",img.overrideSprite?.name=="LilyMod:Gacha" &&
                  ImageConversion.Calls==count+2 && art!=null && retryDecodeAt==0);
            img.gameObject.SetActive(false);
            Draw();
            check("draw-restored",img.overrideSprite==null && art==null);
        } finally {
            ImageConversion.Mode=null;
            ClearArt();manager=null;gacha=default;
        }
    }
}
