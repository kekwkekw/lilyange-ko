using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LilyMod;

public static partial class LilytransStore
{
    private const string Catalog="translations/ko/images.json";
    private static readonly object Gate=new();
    private static Dictionary<string,string[]> _paths=new(),_roots=new();
    internal static volatile bool PendingUiReload;
    private static volatile string CoreRoot;
    internal static volatile string ImageRoot;
    private static string Sets=>Path.Combine(CacheDir,"sets");
    private static string Png(string hash)=>Path.Combine(CacheDir,"objects",hash+".png");
    private static ZipArchive _seed;
    private static DateTime nextSync;
    private static bool Online=>CoreRoot!=LocalCdnDir && Uri.TryCreate(Config.CdnBaseUrl,UriKind.Absolute,out var u) && u.Scheme=="https";
    private static bool ValidHash(string h)=>h!=null && h.Length==64 && h.All(Uri.IsHexDigit);
    internal static bool SafeRel(string p,string prefix,string suffix)=>p!=null && p.StartsWith(prefix,StringComparison.Ordinal)
        && p.EndsWith(suffix,StringComparison.Ordinal) && !p.Contains("..") && !p.Contains("//")
        && Regex.IsMatch(p,@"\A[A-Za-z0-9_./-]+\z");
    private static DateTime CaptureExpiry(JsonElement root,string field="CaptureUntilUtc") =>
        DateTimeOffset.TryParse(GetStr(root,field,""),out var dt) && dt.UtcDateTime<=DateTime.UtcNow.AddHours(8)
            ? dt.UtcDateTime : DateTime.MinValue;
    internal static bool Verified(string file,string hash) => ValidHash(hash) && File.Exists(file) &&
        new FileInfo(file).Length is >0 and <33554432 && Sha256FileHex(file).Equals(hash,StringComparison.OrdinalIgnoreCase);
    private static byte[] ReadSeed(string file,string hash=null)
    {
        lock(Gate) {
            _seed??=new ZipArchive(typeof(LilytransStore).Assembly.GetManifestResourceStream("LilyMod.starter.zip"),ZipArchiveMode.Read);
            var e=_seed.GetEntry(file);
            if(e==null)return null;
            using var input=e.Open();
            using var ms=new MemoryStream();
            input.CopyTo(ms);
            byte[] bytes=ms.ToArray();
            return hash==null || Sha256BytesHex(bytes)==hash ? bytes : null;
        }
    }

    // All references are content IDs. Only completed sets may become visible.
    private static string Pointer(string kind,string token="active")=>Path.Combine(Sets,kind+"."+token);
    private static string Resolve(string kind,string token) {
        var pointer=Pointer(kind,token);
        if(!File.Exists(pointer))return null;
        var hash=File.ReadAllText(pointer);
        return ValidHash(hash)?Path.Combine(Sets,kind+"-"+hash):null;
    }
    private static void Commit(string kind,string dir){
        var active=Pointer(kind);
        var hash=Path.GetFileName(dir).Substring(kind.Length+1);
        var previous=Resolve(kind,"active");
        if(dir==previous)return;
        if(previous!=null && (kind!="core" || previous==CoreRoot))
            AtomicWriteBytes(Pointer(kind,"previous"),File.ReadAllBytes(active));
        AtomicWriteBytes(active,Encoding.ASCII.GetBytes(hash));
    }
    private static Dictionary<string,string> Manifest(string json) {
        using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{AllowDuplicateProperties=false});
        var root=doc.RootElement;
        if(root.GetProperty("schema").GetInt32()!=1 || root.GetProperty("game").GetString()!="lilyange")
            throw new InvalidDataException("manifest");
        return ParseManifest(json);
    }
    private static string CoreId(Dictionary<string,string> files) {
        if(CoreFiles.Any(p=>!files.TryGetValue(p,out var h)||!ValidHash(h)))throw new InvalidDataException("core hashes");
        return Sha256Hex(string.Join("|",CoreFiles.Select(p=>files[p])));
    }
    private static string CoreDir(Dictionary<string,string> files)=>Path.Combine(Sets,"core-"+CoreId(files));
    private static void CheckFile(string path,string hash) {
        if(!Verified(path,hash))throw new InvalidDataException(Path.GetFileName(path));
        if(path.EndsWith(".json")) {
            using var stream=File.OpenRead(path);
            using var doc=JsonDocument.Parse(stream,new JsonDocumentOptions{AllowDuplicateProperties=false});
            if(doc.RootElement.ValueKind!=(path.EndsWith("api_templates.json")?JsonValueKind.Array:JsonValueKind.Object))
                throw new InvalidDataException("shape");
        }
    }
    private static bool TryRestoreCore(string dir) {
        if(dir==null)return false;
        try {
            var files=Manifest(File.ReadAllText(Path.Combine(dir,"manifest.json")));
            if(dir!=LocalCdnDir && dir!=CacheDir && CoreDir(files)!=dir)return false;
            foreach(string rel in CoreFiles)CheckFile(Path.Combine(dir,rel),files[rel]);
            LoadCoreFromDir(dir);
            return true;
        }catch(Exception e){Log?.Warning("[LILY] skipped core: "+e.GetType().Name);return false;}
    }
    private static void Restore() {
        Directory.CreateDirectory(Sets);
        try {
            using var prior=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(RootDir,"translation-status.json")));
            lastGood=prior.RootElement.GetProperty("lastGood").GetString();
        }catch{ }
        var local=File.Exists(Path.Combine(LocalCdnDir,"manifest.json")) && TryRestoreCore(LocalCdnDir);
        if(!local && !TryRestoreCore(Resolve("core","active")) && !TryRestoreCore(Resolve("core","previous")) && !TryRestoreCore(CacheDir)) {
            var raw=ReadSeed("manifest.json");
            var files=Manifest(Encoding.UTF8.GetString(raw));
            var dir=CoreDir(files);
            bool complete=true;
            foreach(var rel in CoreFiles) {
                var target=Path.Combine(dir,rel);
                if(Verified(target,files[rel]))continue;
                var cache=Path.Combine(CacheDir,rel);
                var bytes=Verified(cache,files[rel])?File.ReadAllBytes(cache):ReadSeed(rel,files[rel]);
                if(bytes==null){complete=false;continue;}
                AtomicWriteBytes(target,bytes);
            }
            LoadCoreFromDir(dir);
            if(complete) {
                AtomicWriteBytes(Path.Combine(dir,"manifest.json"),raw);
                Commit("core",dir);
            }
        }
        RestoreDisplay(local);
        if(!Config.EnableImageTranslation){Status("images disabled");return;}
        foreach(var root in (local?new[]{LocalCdnDir}:new[]{Resolve("images","active"),Resolve("images","previous"),CacheDir})) {
            if(root==null)continue;
            try {
                var file=Path.Combine(root,Catalog);
                if(!File.Exists(file))continue;
                if(root!=CacheDir && root!=LocalCdnDir && !Verified(file,Path.GetFileName(root).Substring(7)))continue;
                if(ImagePatch.LoadFromDisk(Path.GetDirectoryName(file))) { ImageRoot=root;break; }
            }catch(Exception e){Log?.Warning("[LILY] skipped image set: "+e.GetType().Name);}
        }
        Status(local?"local":"started");
    }
    internal static string ImageFile(string ko,ImageEntry e) {
        string path=Path.Combine(ko,e.File);
        return File.Exists(path)?path:Png(e.Sha256);
    }
    internal static void TickSync() {
        if(!Online || SyncLifetime.IsCancellationRequested || DateTime.UtcNow<nextSync)return;
        nextSync=DateTime.UtcNow.AddMinutes(20);
        _=Task.Run(SyncWithRetryAsync);
    }
    private static async Task<byte[]> Download(string path,string hash,CancellationToken token) {
        var query=hash??DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();
        using var req=new HttpRequestMessage(HttpMethod.Get,Config.CdnBaseUrl.TrimEnd('/')+"/"+path+"?v="+query);
        req.Headers.CacheControl=new System.Net.Http.Headers.CacheControlHeaderValue{NoCache=true};
        using var res=await Http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        using var stream=await res.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var ms=new MemoryStream();
        var buffer=new byte[65536];
        int n;
        while((n=await stream.ReadAsync(buffer,token).ConfigureAwait(false))>0) {
            if(ms.Length+n>(hash==null?2:32)*1024*1024)throw new InvalidDataException("size");
            ms.Write(buffer,0,n);
        }
        var data=ms.ToArray();
        if(hash!=null && !Sha256BytesHex(data).Equals(hash,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("digest");
        return data;
    }
    private static async Task StageCore(Dictionary<string,string> files,byte[] raw,CancellationToken token) {
        var dir=CoreDir(files);
        var old=CoreRoot;
        var changed=false;
        foreach(var rel in CoreFiles) {
            var dst=Path.Combine(dir,rel);
            var hash=files[rel];
            if(Verified(dst,hash))continue;
            changed=true;
            var prior=new[]{old,CacheDir}.Where(x=>x!=null).Select(x=>Path.Combine(x,rel)).FirstOrDefault(x=>Verified(x,hash));
            var bytes=prior!=null?File.ReadAllBytes(prior):await Download(rel,hash,token);
            AtomicWriteBytes(dst,bytes);
        }
        if(!changed && old==dir && Resolve("core","active")==dir) {
            var stored=Path.Combine(dir,"manifest.json");
            if(!Verified(stored,Sha256BytesHex(raw)))AtomicWriteBytes(stored,raw);
            return;
        }
        foreach(var rel in CoreFiles)CheckFile(Path.Combine(dir,rel),files[rel]);
        var activate=PrepareCore(dir);
        var fontChanged=FontFilePath==null || !Verified(FontFilePath,files[CoreFiles.Last()]);
        token.ThrowIfCancellationRequested();
        AtomicWriteBytes(Path.Combine(dir,"manifest.json"),raw);
        Commit("core",dir);
        activate();
        if(fontChanged)PendingFontReload=true;
        Log?.Msg("[LILY] core active "+Path.GetFileName(dir));
    }
    internal static List<ImageEntry> CheckedImages(string json) {
        using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{AllowDuplicateProperties=false});
        var list=ImagePatch.ParseCatalog(json);
        var images=doc.RootElement.GetProperty("images");
        var count=images.ValueKind==JsonValueKind.Array?images.GetArrayLength():images.EnumerateObject().Count();
        if(count==0 || count!=list.Count || list.Any(x=>!ValidHash(x.Sha256)||!SafeRel(x.File,"images/",".png"))
            || list.GroupBy(x=>x.File).Any(g=>g.Select(x=>x.Sha256).Distinct().Count()!=1))
            throw new InvalidDataException("image catalog");
        return list;
    }
    private static async Task StageImages(Dictionary<string,string> files,CancellationToken token) {
        var sha=files[Catalog];
        if(!ValidHash(sha))throw new InvalidDataException("catalog id");
        var dir=Path.Combine(Sets,"images-"+sha);
        var file=Path.Combine(dir,Catalog);
        var legacy=Path.Combine(CacheDir,Catalog);
        var data=Verified(file,sha)?File.ReadAllBytes(file):Verified(legacy,sha)?File.ReadAllBytes(legacy):await Download(Catalog,sha,token);
        var entries=CheckedImages(Encoding.UTF8.GetString(data));
        await Parallel.ForEachAsync(entries.DistinctBy(x=>x.Sha256),new ParallelOptions{MaxDegreeOfParallelism=4,CancellationToken=token},
            async (e,ct)=>{
                var target=Png(e.Sha256);
                if(Verified(target,e.Sha256))return;
                string rel="translations/ko/"+e.File;
                var old=Path.Combine(CacheDir,rel);
                var bytes=Verified(old,e.Sha256)?File.ReadAllBytes(old):await Download(rel,e.Sha256,ct);
                if(bytes.Length<24 || bytes[0]!=137 || bytes[1]!=80 || bytes[2]!=78 || bytes[3]!=71)
                    throw new InvalidDataException("png");
                AtomicWriteBytes(target,bytes);
            });
        token.ThrowIfCancellationRequested();
        if(ImageRoot==dir && Verified(file,sha) && Resolve("images","active")==dir)return;
        AtomicWriteBytes(file,data);
        Commit("images",dir);
        ImageRoot=dir;
        PendingImageReload=true;
        Log?.Msg("[LILY] images ready "+entries.Count+" "+sha);
    }
    // Keep the rollback slot plus the newest complete content. Do not touch legacy files or incomplete downloads.
    private static void TrimCompletedSets() {
        foreach(string kind in new[]{"core","images"}) {
            var active=Resolve(kind,"active");
            var previous=Resolve(kind,"previous");
            if(active==null || previous==null || active==previous)continue;
            foreach(string folder in Directory.EnumerateDirectories(Sets,kind+"-*")) {
                if(folder==active || folder==previous || folder==ImageRoot || folder==CoreRoot)continue;
                if(!ValidHash(Path.GetFileName(folder).Substring(kind.Length+1)))continue;
                if(!File.Exists(Path.Combine(folder,kind=="core"?"manifest.json":Catalog)))continue;
                if((File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)continue;
                foreach(var rel in kind=="core"?CoreFiles.Append("manifest.json"):new[]{Catalog})
                    File.Delete(Path.Combine(folder,rel));
            }
        }
    }
    // Temporary exact-source additions only for the two verified pre-update dictionaries.
    // New dictionaries always supersede the supplement, including removals and review decisions.
    private static void AddKnownTitles(string root,Dictionary<string,string> ui,Dictionary<string,Dictionary<string,Dictionary<string,string>>> api) {
        using var stream=typeof(LilytransStore).Assembly.GetManifestResourceStream("LilyMod.gacha_titles.json");
        if(stream==null)return;
        using var doc=JsonDocument.Parse(stream);
        void Add(string key,Dictionary<string,string> map) {
            var node=doc.RootElement.GetProperty(key);
            if(!Verified(Path.Combine(root,"translations","ko",key+".json"),node.GetProperty("base").GetString()))return;
            foreach(var pair in node.GetProperty("entries").EnumerateObject())map.TryAdd(pair.Name,pair.Value.GetString());
        }
        Add("ui",ui);
        if(api.TryGetValue("/gacha_index",out var g) && g.TryGetValue("gacha_canvas.gacha_list[*].name",out var names))Add("api_dict",names);
    }

    private static string lastGood="";
    private static void Status(string status) {
        NativeUiPatch.SyncState(status);
        try {
            var now=DateTime.UtcNow.ToString("O");
            if(status=="current")lastGood=now;
            AtomicWriteBytes(Path.Combine(RootDir,"translation-status.json"),JsonSerializer.SerializeToUtf8Bytes(new {
                mod=LilyModCore.ModVersion,utc=now,lastGood,status,core=Path.GetFileName(CoreRoot),images=Path.GetFileName(ImageRoot)
            }));
        } catch { }
    }
    private static async Task<bool> SyncFromCdnAsync(CancellationToken cancellationToken) {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromMinutes(8));
        var token=limit.Token;
        string issue="";
        try {
            var raw=await Download("manifest.json",null,token);
            var files=Manifest(Encoding.UTF8.GetString(raw));
            try {await StageCore(files,raw,token);}
            catch(Exception e){issue="core:"+e.GetType().Name;}
            issue+=await StageDisplay(files,token);
            if(Config.EnableImageTranslation) {
                try {await StageImages(files,token);}
                catch(Exception e){issue+=" images:"+e.GetType().Name;}
            }
        } catch(Exception ex){issue="manifest:"+ex.GetType().Name;}
        if(issue.Length!=0)Log?.Warning("[LILY] deferred "+issue);
        else {
            Log?.Msg("[LILY] CDN current");
            try {TrimCompletedSets();}catch{Log?.Warning("[LILY] cache cleanup postponed");}
        }
        Status(issue==""?"current":issue);
        return issue=="";
    }
}
