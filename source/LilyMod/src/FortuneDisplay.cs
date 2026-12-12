using UnityEngine;
using Il2Cpp;
using Il2CppSpine.Unity;
using Object=UnityEngine.Object;

namespace LilyMod;
internal static partial class Display
{
    static LoginBonusManager bonus;
    static SkeletonGraphic applied;
    static readonly List<(Texture key,Texture before,Texture2D after)> pages=new();
    static float deadline;
    static void Bonus(LoginBonusManager __instance){
        bonus=__instance;deadline=Time.unscaledTime+90;
    }
    static void UndoFortune(){
        foreach(var p in pages){
            try{
                if(applied!=null){
                    var dict=applied.CustomTextureOverride;
                    if(dict.ContainsKey(p.key)&&dict[p.key]==p.after){
                        if(p.before!=null)dict[p.key]=p.before;
                        else dict.Remove(p.key);
                    }
                }
            }catch(Exception e){Fail("fortune restore",e);}
            if(p.after!=null)Object.Destroy(p.after);
        }
        pages.Clear();if(applied!=null)applied.SetMaterialDirty();applied=null;
    }
    static void CheckBonus(){
        var sg=bonus!=null?bonus.Omikuji_sg:null;
        if(applied!=null&&applied==sg&&sg.isActiveAndEnabled&&LilytransStore.Config.EnableImageTranslation){
            if(pages.All(p=>sg.CustomTextureOverride.ContainsKey(p.key)&&sg.CustomTextureOverride[p.key]==p.after))return;
            UndoFortune();bonus=null;return;
        }
        if(pages.Count>0)UndoFortune();
        if(!On(fortune)||!LilytransStore.Config.EnableImageTranslation||Time.unscaledTime>deadline){bonus=null;return;}
        if(sg==null||!sg.isActiveAndEnabled||sg.skeletonDataAsset==null)return;
        var node=sg.transform;
        foreach(string name in fortune.GetProperty("path").GetString().Split('/').Reverse()){
            if(node==null||node.name!=name){bonus=null;return;}
            node=node.parent;
        }
        var assets=sg.skeletonDataAsset.atlasAssets;
        if(assets==null||assets.Length!=1)return;
        var atlas=assets[0].TryCast<SpineAtlasAsset>();
        if(atlas==null||atlas.atlasFile==null||atlas.materials==null)return;
        var meta=fortune.GetProperty("pages");
        if(!sg.allowMultipleCanvasRenderers||Application.version!=fortune.GetProperty("version").GetString()||
           atlas.materials.Length!=4||LilytransStore.Sha256BytesHex(atlas.atlasFile.bytes)!=fortune.GetProperty("atlas").GetString()){
            Info("fortune: unmatched layout or version");bonus=null;return;
        }
        var textures=new Texture[4];
        for(int i=0;i<4;i++){
            var mat=atlas.materials[i];var t=mat.mainTexture;
            if(t==null||t.width!=1024||t.height!=1024||t.name!=meta[i].GetProperty("texture").GetString()||
                mat.name!=meta[i].GetProperty("material").GetString()||!mat.IsKeywordEnabled("_STRAIGHT_ALPHA_INPUT")){
                Info("fortune: unmatched material");bonus=null;return;
            }
            textures[i]=t;
        }
        var map=sg.CustomTextureOverride;if(map==null)return;
        applied=sg;
        for(int i=1;i<4;i++){
            var key=textures[i];
            var tex=new Texture2D(2,2,TextureFormat.RGBA32,false);
            pages.Add((key,map.ContainsKey(key)?map[key]:null,tex));
            if(!ImageConversion.LoadImage(tex,meta[i].GetProperty("png").GetBytesFromBase64(),true)||tex.width!=1024||tex.height!=1024)
                throw new InvalidDataException("fortune page");
            tex.filterMode=key.filterMode;tex.wrapMode=key.wrapMode;tex.name="LilyMod:fortune"+(i+1);
        }
        foreach(var p in pages)map[p.key]=p.after;
        sg.SetMaterialDirty();Info("fortune 3/3 applied");
    }
}
