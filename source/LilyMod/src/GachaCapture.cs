using System.Text.Json;
using System.Text.RegularExpressions;
using UnityEngine;
using Object=UnityEngine.Object;

namespace LilyMod;

// A fresh, bounded list of public image identities. Never persist an API response or user data.
internal static partial class Display
{
    internal static bool CaptureGpu {
        get {
            var c=LilytransStore.Config;
            return c!=null && (c.GachaCaptureUntilUtc>DateTime.UtcNow ||
                (c.EnableAuthCapture && c.CaptureUntilUtc>DateTime.UtcNow && c.CaptureMode=="broad"));
        }
    }
    sealed class Slot {
        public int id {get;init;}
        public bool sub {get;init;}
        public string url {get;init;}
        public string revision {get;set;}
        public string sourcePng {get;set;}
        public string probeGpu {get;set;}
        public bool visible {get;set;}
        public string state {get;set;}="pending";
        internal string folder,file;
        internal int attempts;
    }
    static Slot[] pendingSlots;
    static readonly List<Slot> slots=new();
    static readonly HashSet<(int,string)> displayed=new();
    static DateTime nextProbe;
    static readonly Regex SlotUrl=new(@"\Ahttps://lilyange\.webaccel\.saikyo\.biz/img/mgacha/([0-9]{1,10})/(gacha_img(_[0-9]{1,3})?)(?:\?([0-9]{8,14}))?\z");
    internal static void ReadGachaSlots(string raw){
        if(!CaptureGpu||raw.Length>4*1024*1024)return;
        try {
            using var json=JsonDocument.Parse(raw);
            var list=new List<Slot>();
            foreach(var row in json.RootElement.GetProperty("gacha_canvas").GetProperty("gacha_list").EnumerateArray()){
                if(!row.TryGetProperty("id",out var field)||!int.TryParse(field.ToString(),out var id)||id<=0)continue;
                void Add(JsonElement value,bool sub){
                    if(value.ValueKind!=JsonValueKind.String||list.Count>=128)return;
                    var url=value.GetString();
                    var match=SlotUrl.Match(url);
                    if(!match.Success||match.Groups[3].Success!=sub)return;
                    var bare=url.Split('?')[0];
                    if(list.Any(s=>s.id==id&&s.url==bare))return;
                    list.Add(new Slot{id=id,sub=sub,url=bare,folder=match.Groups[1].Value,
                        file=match.Groups[2].Value,revision=match.Groups[4].Value});
                }
                if(row.TryGetProperty("gacha_image_url",out var main))Add(main,false);
                if(row.TryGetProperty("gacha_image_sub_url",out var extra)){
                    if(extra.ValueKind==JsonValueKind.Array)foreach(var v in extra.EnumerateArray())Add(v,true);
                    else Add(extra,true);
                }
            }
            Interlocked.Exchange(ref pendingSlots,list.ToArray());
        }catch(Exception e){Info("gacha inventory "+e.GetType().Name);}
    }
    static void SaveSlots(){
        if(!CaptureGpu)return;
        foreach(var s in slots)s.visible=s.probeGpu!=null && displayed.Contains((s.id,s.probeGpu));
        var data=JsonSerializer.SerializeToUtf8Bytes(new{schema=1,slots});
        LilytransStore.AtomicWriteBytes(Path.Combine(LilytransStore.RootDir,"gacha_gpu.json"),data);
    }
    static void RecordVisible(int id,string key){
        if(id<1||displayed.Count>=256||!displayed.Add((id,key)))return;
        // Do not infer a slot from the first frame after selection. It can still show the previous tab.
        if(slots.Any(s=>s.id==id&&s.probeGpu==key)){
            try {SaveSlots();}catch(Exception e){Fail("GPU save",e);}
        }
    }
    static void ProbeCache(){
        var list=Interlocked.Exchange(ref pendingSlots,null);
        if(list!=null){
            slots.Clear();slots.AddRange(list);displayed.Clear();
            nextProbe=DateTime.MinValue;SaveSlots();
            Info("gacha capture slots="+slots.Count);
        }
        if(slots.Count==0||DateTime.UtcNow<nextProbe)return;
        nextProbe=DateTime.UtcNow.AddMilliseconds(400);
        var s=slots.Where(s=>s.state=="pending"||s.state=="missing")
            .OrderBy(x=>x.attempts).FirstOrDefault();
        if(s==null||s.attempts>=6){nextProbe=DateTime.MaxValue;return;}
        s.attempts++;
        s.state="error";
        try {
            var dir=Path.Combine(Application.persistentDataPath,"assets","res","img","mgacha",s.folder);
            var paths=Directory.Exists(dir)?Directory.GetFiles(dir,s.file+"_*")
                .Where(p=>Regex.IsMatch(Path.GetFileName(p),@"\A"+s.file+@"_[0-9]{8,14}\z"))
                .Where(p=>s.revision==""||p.EndsWith("_"+s.revision,StringComparison.Ordinal)).Take(2).ToArray():Array.Empty<string>();
            if(paths.Length!=1){
                s.state=paths.Length==0?"missing":"ambiguous";
                return;
            }
            var path=paths[0];
            s.revision=Path.GetFileName(path).Substring(s.file.Length+1);
            if(new FileInfo(path).Length is <33 or >16777216)return;
            var b=File.ReadAllBytes(path);
            if(b.Length<33||!b.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})||
                System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(16,4))!=2000||
                System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(20,4))!=720)return;
            // Decode without touching the live sprite. Same GPU readback as the on-screen path.
            var tex=new Texture2D(2,2,TextureFormat.RGBA32,false);
            try {
                if(!ImageConversion.LoadImage(tex,b,true)||tex.width!=2000||tex.height!=720)return;
                s.sourcePng=LilytransStore.Sha256BytesHex(b);
                s.probeGpu=GpuDigest(tex);
                s.state="measured";
            }finally{Object.Destroy(tex);}
        }finally{SaveSlots();}
    }
}
