using System.Text.Json;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.UI;
using Il2Cpp;
using Object=UnityEngine.Object;

namespace LilyMod;
internal static partial class Display
{
    static GachaCanvasManager manager;
    static GameObject art;
    static Image owner;
    static Sprite original,overlay,priorOverride,baseSprite;
    static int selection;
    static int cacheMisses;
    static float retryCacheAt;
    static long retryDecodeAt;
    static readonly TextureDecode plateDecoder=new();
    static CanvasGroup alpha;
    static readonly Dictionary<int,(Texture2D tex,string hash)> fingerprints=new();
    static Image observed;
    static bool search;
    internal static void Observe(Image target){
        if(target.name!="GachaImage"||target.transform.parent?.name!="GachaImageGroup")return;
        observed=target;search=true;

    }
    static void View(GachaCanvasManager __instance){manager=__instance;}
    static void ClearArt(){
        cacheMisses=0;retryCacheAt=0;retryDecodeAt=0;
        if(art!=null){art.SetActive(false);Object.Destroy(art);}
        if(overlay!=null){
            if(owner!=null&&owner.overrideSprite==overlay)owner.overrideSprite=priorOverride;
            Object.Destroy(overlay);
        }
        alpha=null;priorOverride=null;baseSprite=null;overlay=null;art=null;owner=null;original=null;selection=0;
    }
    static string Fingerprint(Texture2D tex){
        var id=tex.GetInstanceID();
        if(fingerprints.TryGetValue(id,out var row)&&row.tex==tex)return row.hash;
        if(fingerprints.Count>=24)fingerprints.Clear();
        if(!tex.isReadable){
            var gpu=GpuDigest(tex);
            fingerprints[id]=(tex,gpu);
            return gpu;
        }
        var hash=LilytransStore.Sha256SpanHex(MemoryMarshal.AsBytes(tex.GetPixels32().AsSpan()));
        fingerprints[id]=(tex,hash);
        return hash;
    }
    static string GpuDigest(Texture2D tex){
            var rt=RenderTexture.GetTemporary(tex.width,tex.height,0,RenderTextureFormat.ARGB32);
            var previous=RenderTexture.active;
            Texture2D copy=null;
            try{
                Graphics.Blit(tex,rt);
                RenderTexture.active=rt;
                copy=new Texture2D(tex.width,tex.height,TextureFormat.RGBA32,false);
                copy.ReadPixels(new Rect(0,0,tex.width,tex.height),0,0);
                var digest=LilytransStore.Sha256SpanHex(MemoryMarshal.AsBytes(copy.GetPixels32().AsSpan()));
                return digest;
            }finally{RenderTexture.active=previous;RenderTexture.ReleaseTemporary(rt);if(copy!=null)Object.Destroy(copy);}
    }
    // A90 uses GPU-only textures. The GPU digest only selects a candidate.
    // Require the full verified cache file too. An old sprite can outlive its tab.
    static bool Match(string key,int id,out JsonElement result) {
        var routes=gacha.GetProperty("routes");
        if(routes.TryGetProperty(key,out result)&&id==result.GetProperty("id").GetInt32())return true;
        foreach(var item in routes.EnumerateObject()){
            var r=item.Value;
            if(id!=r.GetProperty("id").GetInt32()||!r.TryGetProperty("observedGpu",out var v)||
                v.GetString()!=key)continue;
            var url=r.GetProperty("url").GetString();
            var m=System.Text.RegularExpressions.Regex.Match(url,@"/img/mgacha/(\d{1,10})/(gacha_img(?:_\d{1,3})?)\z");
            if(!m.Success)continue;
            var revision=r.GetProperty("revision").GetString();
            if(!System.Text.RegularExpressions.Regex.IsMatch(revision,@"\A[0-9]{8,14}\z"))continue;
            var rel=Path.Combine("assets","res","img","mgacha",m.Groups[1].Value,m.Groups[2].Value+"_"+revision);
            var file=Path.Combine(Application.persistentDataPath,rel);
            if(!File.Exists(file))file=Path.GetFullPath(Path.Combine(LilytransStore.RootDir,"..","..","..",rel));
            bool ready;
            try{ready=LilytransStore.Verified(file,r.GetProperty("sourcePng").GetString());}
            catch(IOException){ready=false;}
            catch(UnauthorizedAccessException){ready=false;}
            if(!ready){
                // A texture can appear before the cache writer finishes. Retry only
                // the exact GPU candidate, at most six times, without another blit.
                if(cacheMisses==0)Info("unmatched cache "+id);
                if(cacheMisses<6)retryCacheAt=Time.unscaledTime+Math.Min(8f,0.5f*(1<<cacheMisses++));
                return false;
            }
            result=r;return true;
        }
        return false;
    }
    static RectTransform Child(Transform parent,string name,Vector2 min,Vector2 max){
        var rt=new GameObject(name).AddComponent<RectTransform>();
        rt.SetParent(parent,false);rt.anchorMin=min;rt.anchorMax=max;rt.offsetMin=rt.offsetMax=Vector2.zero;
        return rt;
    }
    static readonly Dictionary<string,Sprite> tiles=new();
    static void DropTiles(){
        foreach(var tile in tiles.Values)if(tile!=null){
            if(tile.texture!=null)Object.Destroy(tile.texture);
            Object.Destroy(tile);
        }
        tiles.Clear();
    }
    static byte[] ReadPlate(string key,int expectedBytes,int width,int height) {
        try {
            var bytes=File.ReadAllBytes(LilytransStore.GachaPlateFile(key));
            if(bytes.Length!=expectedBytes || LilytransStore.Sha256BytesHex(bytes)!=key ||
                LilytransStore.PngSize(bytes)!=(width,height))throw new InvalidDataException("gacha plate");
            return bytes;
        } catch {
            LilytransStore.FlagPlateCorrupted(key);
            throw;
        }
    }
    static Texture2D PlateTexture(string key,int expectedBytes,int width,int height){
        if(plateDecoder.Waiting(key,key))return null;
        var bytes=ReadPlate(key,expectedBytes,width,height);
        return plateDecoder.Load(key,key,bytes,width,height);
    }
    static bool Label(Transform parent,JsonElement l){
        float x=l[0].GetSingle(),y=l[1].GetSingle(),w=l[2].GetSingle(),h=l[3].GetSingle();
        var key=l[7].GetString();
        if(!tiles.TryGetValue(key,out var tile)||tile==null||tile.texture==null){
            int expectedBytes=gacha.GetProperty("plates").GetProperty(key).GetProperty("bytes").GetInt32();
            var tex=PlateTexture(key,expectedBytes,(int)w*2,(int)h*2);
            if(tex==null)return false;
            tex.wrapMode=TextureWrapMode.Clamp;tex.filterMode=FilterMode.Bilinear;
            tile=Sprite.Create(tex,new Rect(0,0,tex.width,tex.height),new Vector2(.5f,.5f));
            tile.name="LilyMod:Caption";tiles[key]=tile;
        }
        var rt=Child(parent,"KO",new Vector2(x/2000f,1-(y+h)/720f),new Vector2((x+w)/2000f,1-y/720f));
        var plate=rt.gameObject.AddComponent<Image>();plate.raycastTarget=false;plate.sprite=tile;
        return true;
    }
    static void Draw(){
        if(!ImagePatch.Korean){fingerprints.Clear();return;}
        if(search&&observed!=null&&observed.gameObject.activeInHierarchy){
            manager=observed.GetComponentInParent<GachaCanvasManager>()??Object.FindObjectOfType<GachaCanvasManager>();
            search=false;
        }
        if((manager==null&&observed==null)||!On(gacha)||!LilytransStore.Config.EnableImageTranslation){
            ClearArt();DropTiles();manager=null;fingerprints.Clear();return;
        }
        var target=observed!=null?observed:manager.Image_GachaImage;
        if(target==null){ClearArt();DropTiles();fingerprints.Clear();return;}
        if(!target.gameObject.activeInHierarchy){ClearArt();DropTiles();manager=null;observed=null;fingerprints.Clear();return;}
        if(target.sprite==null&&target.overrideSprite==null){if(owner!=null)ClearArt();return;}
        var id=manager!=null?manager.GetSelectGachaId():-1;var sprite=target.m_OverrideSprite!=null?target.m_OverrideSprite:target.sprite;
        if(sprite==overlay&&overlay!=null&&owner==target)sprite=original;
        bool same=owner==target&&selection==id&&sprite==original&&baseSprite==target.sprite;
        if(same&&(retryCacheAt==0||Time.unscaledTime<retryCacheAt)&&
           (retryDecodeAt==0||Environment.TickCount64<retryDecodeAt)){
            if(alpha!=null)alpha.alpha=target.color.a*target.canvasRenderer.GetAlpha();
            return;
        }
        int attempts=same?cacheMisses:0;
        ClearArt();
        cacheMisses=attempts;
        priorOverride=target.m_OverrideSprite;
        baseSprite=target.sprite;
        sprite=priorOverride!=null?priorOverride:baseSprite;
        if(sprite==null)return;

        owner=target;selection=id;original=sprite;
        var tex=sprite.texture;

        if(tex==null||tex.width!=2000||tex.height!=720)return;
        bool known=gacha.GetProperty("routes").EnumerateObject().Any(v=>v.Value.GetProperty("id").GetInt32()==id);
        if(!known&&!CaptureGpu)return;
        var key=Fingerprint(tex);
        if(CaptureGpu&&!tex.isReadable)RecordVisible(id,key);
        if(!known)return;
        if(LilytransStore.Config.EnableDebugLog)Info($"gacha {id} {key} readable={tex.isReadable}");
        if(!Match(key,id,out var r))return;
        // Clear even a partially drawn label set. Retain only the original
        // selection so a changed tab is still handled immediately.
        void Retry(long until){
            var prior=priorOverride;var basis=baseSprite;
            ClearArt();
            owner=target;selection=id;original=sprite;baseSprite=basis;priorOverride=prior;
            retryDecodeAt=until;
        }
        if(r.TryGetProperty("replacement",out var rep)){
            string binding="url:"+r.GetProperty("url").GetString(),hash=rep.GetString();
            var replacement=ImagePatch.MatchedTexture(binding,hash);
            if(replacement==null){Retry(ImagePatch.Decoder.Deadline(binding,hash));return;}
            if(replacement.width!=tex.width||replacement.height!=tex.height)return;
            var pivot=sprite.pivot;
            overlay=Sprite.Create(replacement,sprite.rect,new Vector2(pivot.x/sprite.rect.width,pivot.y/sprite.rect.height),sprite.pixelsPerUnit);
            overlay.name="LilyMod:Gacha";target.overrideSprite=overlay;Info("artwork "+id);
        }
        if(r.GetProperty("labels").GetArrayLength()==0)return;
        var layer=Child(target.rectTransform,"LilyModCaption",Vector2.zero,Vector2.one);art=layer.gameObject;
        alpha=art.AddComponent<CanvasGroup>();alpha.blocksRaycasts=false;alpha.interactable=false;
        alpha.alpha=target.color.a*target.canvasRenderer.GetAlpha();
        foreach(var l in r.GetProperty("labels").EnumerateArray()){
            if(Label(layer,l))continue;
            var hash=l[7].GetString();
            Retry(plateDecoder.Deadline(hash,hash));
            return;
        }
        Info("gacha displayed "+id+" sub="+r.GetProperty("sub").GetBoolean());
    }
}
