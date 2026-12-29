using UnityEngine;
using Object = UnityEngine.Object;

namespace LilyMod;

// Unity thread only. A decoder failure is not evidence of bad bytes on disk.
// Retry on demand, independently for each binding and revision.
internal sealed class TextureDecode
{
    readonly Dictionary<(string key,string hash),(long until,int delay)> failed=new();
    internal void Reset()=>failed.Clear();
    internal long Deadline(string key,string hash)=>failed.TryGetValue((key,hash),out var f)?f.until:0;
    internal bool Waiting(string key,string hash)=>Deadline(key,hash)>Environment.TickCount64;

    internal Texture2D Load(string key,string hash,byte[] verified,int width,int height)
    {
        var id=(key,hash);
        Texture2D texture=null;
        string reason="rejected";
        try {
            texture=new Texture2D(2,2,TextureFormat.RGBA32,false);
            if(ImageConversion.LoadImage(texture,verified,true) && texture.width==width && texture.height==height) {
                failed.Remove(id);
                return texture;
            }
        } catch(Exception e) {
            reason=e.GetType().Name;
        }
        if(texture!=null)Object.Destroy(texture);
        bool repeat=failed.TryGetValue(id,out var previous);
        int delay=repeat?Math.Min(30000,previous.delay*2):1000;
        failed[id]=(Environment.TickCount64+delay,delay);
        if(!repeat)LilytransStore.Log?.Warning($"[LILY-IMG] decode {reason} sha={hash[..12]} retry on demand");
        return null;
    }
}
