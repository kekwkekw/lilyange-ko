using System.Buffers.Binary;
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
    internal static volatile bool ImageCorrupted;
    internal static void FlagAssetCorrupted()=>ImageCorrupted=true;
    internal static string GachaPlateFile(string sha) {
        if(CoreRoot==LocalCdnDir) {
            var path=Path.Combine(LocalCdnDir,"translations","ko","display","gacha","plates",sha+".png");
            if(File.Exists(path))return path;
        }
        return Png(sha);
    }
    private static string Sets=>Path.Combine(CacheDir,"sets");
    private static string Png(string hash)=>Path.Combine(CacheDir,"objects",hash+".png");
    private static ZipArchive _seed;
    private static DateTime nextSync;
    private static bool Online=>CoreRoot!=LocalCdnDir && IsAllowedCdnUrl(Config.CdnBaseUrl,Config.AllowCustomCdnUrl);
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
        try {
            if(!File.Exists(pointer)||new FileInfo(pointer).Length!=64)return null;
            var hash=File.ReadAllText(pointer);
            return ValidHash(hash)?Path.Combine(Sets,kind+"-"+hash):null;
        }catch(Exception e) when (e is IOException or UnauthorizedAccessException){return null;}
    }
    private static void Commit(string kind,string dir,string loaded=null){
        var active=Pointer(kind);
        var hash=Path.GetFileName(dir).Substring(kind.Length+1);
        var previous=Resolve(kind,"active");
        if(dir==previous)return;
        // A bad active set may have been skipped at boot. Never copy it over the working fallback.
        if(previous!=null && previous==loaded)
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
    private static byte[] ReadVerified(string path,string hash) {
        if(!ValidHash(hash) || !File.Exists(path) || new FileInfo(path).Length is <=0 or >=33554432)return null;
        var bytes=File.ReadAllBytes(path);
        return Sha256BytesHex(bytes).Equals(hash,StringComparison.OrdinalIgnoreCase)?bytes:null;
    }
    private static JsonDocument CheckFile(string path,string hash) {
        if(path.EndsWith(".ttf")) {
            if(!Verified(path,hash))throw new InvalidDataException(Path.GetFileName(path));
            using var font=File.OpenRead(path);
            Span<byte> header=stackalloc byte[16];
            font.ReadExactly(header[..12]);
            int count=BinaryPrimitives.ReadUInt16BigEndian(header[4..]);
            if(BinaryPrimitives.ReadUInt32BigEndian(header) is not (0x00010000 or 0x4f54544f)
                || count is <1 or >256 || 12+count*16>font.Length)
                throw new InvalidDataException("font directory");
            bool cmap=false,head=false;
            for(int i=0;i<count;i++) {
                font.ReadExactly(header);
                long offset=BinaryPrimitives.ReadUInt32BigEndian(header[8..]);
                long length=BinaryPrimitives.ReadUInt32BigEndian(header[12..]);
                if(offset+length>font.Length)throw new InvalidDataException("font table");
                if(header[..4].SequenceEqual("cmap"u8)&&length>=4)cmap=true;
                if(header[..4].SequenceEqual("head"u8)&&length>=54)head=true;
            }
            if(!cmap||!head)throw new InvalidDataException("font tables");
            return null;
        }
        var bytes=hash==null?File.ReadAllBytes(path):ReadVerified(path,hash);
        if(bytes==null)throw new InvalidDataException(Path.GetFileName(path));
        var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{AllowDuplicateProperties=false});
        if(doc.RootElement.ValueKind!=(path.EndsWith("api_templates.json")?JsonValueKind.Array:JsonValueKind.Object)) {
            doc.Dispose();
            throw new InvalidDataException("shape");
        }
        return doc;
    }
    private static bool TryRestoreCore(string dir) {
        if(dir==null)return false;
        try {
            var files=Manifest(File.ReadAllText(Path.Combine(dir,"manifest.json")));
            if(dir!=LocalCdnDir && dir!=CacheDir && CoreDir(files)!=dir)return false;
            PrepareCore(dir,files)();
            return true;
        }catch(Exception e){Log?.Warning("[LILY] skipped core: "+e.GetType().Name);return false;}
    }
    private static void Restore() {
        Directory.CreateDirectory(Sets);
        try {
            using var prior=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(RootDir,"translation-status.json")));
            lastGood=prior.RootElement.GetProperty("lastGood").GetString();
        }catch{ }
        var local=Config.UseLocalCdn && File.Exists(Path.Combine(LocalCdnDir,"manifest.json")) && TryRestoreCore(LocalCdnDir);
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
                string sha=root==CacheDir||root==LocalCdnDir?
                    Manifest(File.ReadAllText(Path.Combine(root,"manifest.json"))).GetValueOrDefault(Catalog):
                    Path.GetFileName(root).Substring(7);
                var data=ReadVerified(file,sha);
                if(data==null)continue;
                var entries=CheckedImages(Encoding.UTF8.GetString(data),out var specs);
                var ko=Path.GetDirectoryName(file);
                if(entries.DistinctBy(e=>ImageFile(ko,e)).Any(e=>
                    !HasValidObjectMeta(ImageFile(ko,e),specs[e.Sha256])))continue;
                if(ImagePatch.LoadFromDisk(ko,sha,entries)) { ImageRoot=root;break; }
            }catch(Exception e){Log?.Warning("[LILY] skipped image set: "+e.GetType().Name);}
        }
        Status(local?"local":"started");
    }
    internal static string ImageFile(string ko,ImageEntry e) {
        if(ko.StartsWith(Sets+Path.DirectorySeparatorChar,StringComparison.Ordinal))return Png(e.Sha256);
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
        var activate=PrepareCore(dir,files);
        var fontChanged=FontFilePath==null || !Verified(FontFilePath,files[CoreFiles.Last()]);
        token.ThrowIfCancellationRequested();
        AtomicWriteBytes(Path.Combine(dir,"manifest.json"),raw);
        Commit("core",dir,old);
        activate();
        if(fontChanged)PendingFontReload=true;
        Log?.Msg("[LILY] core active "+Path.GetFileName(dir));
    }
    internal static List<ImageEntry> CheckedImages(string json)=>CheckedImages(json,out _);
    private static List<ImageEntry> CheckedImages(string json,out Dictionary<string,(int w,int h,int size)> specs) {
        using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{AllowDuplicateProperties=false});
        var list=new List<ImageEntry>();
        var metadata=new Dictionary<string,(int w,int h,int size)>();
        var paths=new Dictionary<string,string>(StringComparer.Ordinal);
        void Add(string key,JsonElement row) {
            var e=ImagePatch.ParseEntry(key,row);
            if(e==null || !ValidHash(e.Sha256) || !SafeRel(e.File,"images/",".png") ||
                (paths.TryGetValue(e.File,out var prior) && prior!=e.Sha256))
                throw new InvalidDataException("image catalog");
            var spec=(e.Width,e.Height,e.Bytes);
            if(e.Width is <1 or >16384 || e.Height is <1 or >16384 || e.Bytes is <0 or >=33554432 ||
                (row.TryGetProperty("bytes",out var b) && b.ValueKind!=JsonValueKind.Number) ||
                (metadata.TryGetValue(e.Sha256,out var old) && old!=spec))
                throw new InvalidDataException("image metadata");
            paths[e.File]=e.Sha256;
            metadata[e.Sha256]=spec;
            list.Add(e);
        }
        var images=doc.RootElement.GetProperty("images");
        if(images.ValueKind==JsonValueKind.Array)foreach(var row in images.EnumerateArray())Add(null,row);
        else foreach(var row in images.EnumerateObject())Add(row.Name,row.Value);
        if(list.Count==0)throw new InvalidDataException("image catalog");
        specs=metadata;
        return list;
    }
    internal static (int width,int height) PngSize(byte[] bytes)=>PngSize(bytes.AsSpan());
    private static (int width,int height) PngSize(ReadOnlySpan<byte> png) {
        if(png.Length<57 || BinaryPrimitives.ReadUInt64BigEndian(png)!=0x89504e470d0a1a0a ||
           BinaryPrimitives.ReadUInt32BigEndian(png[8..])!=13 || !png[12..16].SequenceEqual("IHDR"u8))
            throw new InvalidDataException("png header");
        int w=BinaryPrimitives.ReadInt32BigEndian(png[16..]),h=BinaryPrimitives.ReadInt32BigEndian(png[20..]);
        if(w is <1 or >16384 || h is <1 or >16384)throw new InvalidDataException("png dimensions");
        bool data=false;
        for(int p=33;p<=png.Length-12;) {
            int length=BinaryPrimitives.ReadInt32BigEndian(png[p..]);
            if(length<0 || length>png.Length-p-12)break;
            var kind=png.Slice(p+4,4);
            if(kind.SequenceEqual("IDAT"u8)&&length>0)data=true;
            if(kind.SequenceEqual("IEND"u8)) {
                if(data && length==0 && p+12==png.Length)return (w,h);
                break;
            }
            p+=12+length;
        }
        throw new InvalidDataException("png chunks");
    }
    private static void CheckPng(ReadOnlySpan<byte> bytes,(int w,int h,int size) spec) {
        if((spec.size!=0 && bytes.Length!=spec.size) || PngSize(bytes)!=(spec.w,spec.h))
            throw new InvalidDataException("png dimensions or length");
    }
    private static bool HasValidObjectMeta(string path,(int w,int h,int size) spec) {
        if(!File.Exists(path))return false;
        var len=new FileInfo(path).Length;
        return spec.size>0 ? len==spec.size : len is >=57 and <33554432;
    }
    private static bool VerifiedImage(string path,string hash,(int w,int h,int size) spec,out FileStamp stamp) {
        stamp=default;
        if(!File.Exists(path))return false;
        // Capture identity at the start of this read, not after every other download has finished.
        stamp=ImageStamp(path);
        using var f=File.OpenRead(path);
        if(f.Length is <57 or >=33554432)return false;
        var buffer=System.Buffers.ArrayPool<byte>.Shared.Rent((int)f.Length);
        try {
            var bytes=buffer.AsSpan(0,(int)f.Length);
            f.ReadExactly(bytes);
            if(Sha256SpanHex(bytes)!=hash)return false;
            CheckPng(bytes,spec);
            return true;
        }finally{System.Buffers.ArrayPool<byte>.Shared.Return(buffer);}
    }
    private readonly record struct FileStamp(string Path,long Length,DateTime Time);
    private static FileStamp ImageStamp(string path) {
        var file=new FileInfo(path);
        return new(path,file.Length,file.LastWriteTimeUtc);
    }
    // Cancellation can withdraw queued work. Once Unity owns the switch, wait for it to commit or roll back.
    private sealed class MainSwitch(CancellationToken token) {
        int claimed;
        readonly TaskCompletionSource done=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool TryClaim()=>Interlocked.Exchange(ref claimed,1)==0;
        internal void Success()=>done.TrySetResult();
        internal void Fail(Exception ex)=>done.TrySetException(ex);
        internal async Task WaitAsync(){
            using var registration=token.Register(()=>{if(TryClaim())done.TrySetCanceled(token);});
            await done.Task.ConfigureAwait(false);
        }
    }
    private sealed record ImageInstall(string Dir,string Hash,CancellationToken Token,FileStamp[] Objects,List<ImageEntry> Entries) {
        internal readonly MainSwitch Switch=new(Token);
        internal bool Changed=>Objects.Any(file=>ImageStamp(file.Path)!=file);
    }
    private static ImageInstall imageInstall;
    // Only the Unity thread may switch live bindings. Wait for its acknowledgement before reporting success.
    internal static void ActivatePendingImages(Action refresh,Action clear) {
        var request=Interlocked.Exchange(ref imageInstall,null);
        if(request==null || !request.Switch.TryClaim())return;
        var old=ImageRoot;
        bool loaded=false;
        try {
            request.Token.ThrowIfCancellationRequested();
            var path=Path.Combine(request.Dir,Catalog);
            // Detect replacement between worker verification and this frame without hashing every PNG on Unity.
            if(!Verified(path,request.Hash)||request.Changed)
                throw new InvalidDataException("staged images changed");
            if(!ImagePatch.LoadFromDisk(Path.GetDirectoryName(path),request.Hash,request.Entries))
                throw new InvalidDataException("image activation");
            loaded=true;
            refresh();
            request.Token.ThrowIfCancellationRequested();
            Commit("images",request.Dir,old);
            ImageRoot=request.Dir;
            request.Switch.Success();
        }catch(Exception e){
            if(loaded) {
                try {
                    if(old==null || !ImagePatch.LoadFromDisk(Path.GetDirectoryName(Path.Combine(old,Catalog))))clear();
                    refresh();
                }
                catch(Exception ex){Log?.Warning("[LILY] image rollback: "+ex.GetType().Name);}
            }
            request.Switch.Fail(e);
        }
    }
    private static async Task StageImages(Dictionary<string,string> files,CancellationToken token) {
        var sha=files[Catalog];
        if(!ValidHash(sha))throw new InvalidDataException("catalog id");
        var dir=Path.Combine(Sets,"images-"+sha);
        var file=Path.Combine(dir,Catalog);
        var legacy=Path.Combine(CacheDir,Catalog);
        var cached=ReadVerified(file,sha);
        var data=cached??ReadVerified(legacy,sha)??await Download(Catalog,sha,token);
        var entries=CheckedImages(Encoding.UTF8.GetString(data),out var specs);
        int repaired=0;
        var objects=entries.DistinctBy(x=>x.Sha256).ToArray();
        token.ThrowIfCancellationRequested();
        if(!ImageCorrupted && ImageRoot==dir && Resolve("images","active")==dir && cached!=null &&
            objects.All(e=>HasValidObjectMeta(Png(e.Sha256),specs[e.Sha256])))return;
        var stamps=new FileStamp[objects.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0,objects.Length),new ParallelOptions{MaxDegreeOfParallelism=4,CancellationToken=token},
            async (i,ct)=>{
                var e=objects[i];
                var target=Png(e.Sha256);
                if(VerifiedImage(target,e.Sha256,specs[e.Sha256],out stamps[i]))return;
                string rel="translations/ko/"+e.File;
                var old=Path.Combine(CacheDir,rel);
                var bytes=Verified(old,e.Sha256)?File.ReadAllBytes(old):await Download(rel,e.Sha256,ct);
                CheckPng(bytes,specs[e.Sha256]);
                AtomicWriteBytes(target,bytes);
                if(!VerifiedImage(target,e.Sha256,specs[e.Sha256],out stamps[i]))
                    throw new InvalidDataException("staged object");
                Interlocked.Increment(ref repaired);
            });
        token.ThrowIfCancellationRequested();
        var request=new ImageInstall(dir,sha,token,stamps,entries);
        if(repaired==0 && ImageRoot==dir && Verified(file,sha) && Resolve("images","active")==dir) {
            if(request.Changed)throw new InvalidDataException("active images changed");
            ImageCorrupted=false;
            return;
        }
        AtomicWriteBytes(file,data);
        if(Interlocked.CompareExchange(ref imageInstall,request,null)!=null)
            throw new InvalidOperationException("image activation pending");
        PendingImageReload=true;
        try {await request.Switch.WaitAsync().ConfigureAwait(false);}
        finally {Interlocked.CompareExchange(ref imageInstall,null,request);}
        ImageCorrupted=false;
        Log?.Msg("[LILY] images ready "+entries.Count+" "+sha);
    }
    private static bool IsLink(string path)=>(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0;
    private static bool ManagedPath(string root,string rel) {
        if(IsLink(root))return false;
        var path=root;
        foreach(var part in rel.Split('/')) {
            path=Path.Combine(path,part);
            try {if(IsLink(path))return false;}
            catch(FileNotFoundException){break;}
            catch(DirectoryNotFoundException){break;}
        }
        return true;
    }
    private static void TrimCompletedSets() {
        if(IsLink(CacheDir) || IsLink(Sets))return;
        var live=DisplayRoots.Values.Select(v=>v.dir).Append(CoreRoot).Append(ImageRoot)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(string kind in new[]{"core","images","gacha","news","fortune"}) {
            var active=Resolve(kind,"active");
            var previous=Resolve(kind,"previous");
            if(active==null || previous==null)continue;
            live.Add(active);
            live.Add(previous);
            var marker=kind=="core"?"manifest.json":kind=="images"?Catalog:Rel(kind);
            var files=kind=="core"?CoreFiles.Append(marker).ToArray():new[]{marker};
            foreach(string folder in Directory.EnumerateDirectories(Sets,kind+"-*")) {
                if(live.Contains(folder) || !ValidHash(Path.GetFileName(folder)[(kind.Length+1)..]))continue;
                if(files.Any(rel=>!ManagedPath(folder,rel)) || !File.Exists(Path.Combine(folder,marker)))continue;
                foreach(var rel in files)File.Delete(Path.Combine(folder,rel));
                foreach(var rel in new[]{"translations/ko/display","translations/ko","translations","fonts",""}) {
                    try {
                        var path=Path.Combine(folder,rel);
                        if(Directory.Exists(path) && ManagedPath(folder,rel))Directory.Delete(path,false);
                    } catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        if(ImageRoot!=null || !Config.EnableImageTranslation)PruneUnusedObjects();
    }
    private static void PruneUnusedObjects() {
        var objects=Path.Combine(CacheDir,"objects");
        if(!Directory.Exists(objects) || IsLink(objects))return;
        var keepShas=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Finish validating every retained catalog before considering any deletion.
        try {
            foreach(var kind in new[]{"images","gacha"}) {
                var roots=new HashSet<string>();
                var loaded=kind=="images"?ImageRoot:DisplayRoots.GetValueOrDefault("gacha").dir;
                if(loaded!=null)roots.Add(loaded);
                foreach(var slot in new[]{"active","previous"}) {
                    try {if(IsLink(Pointer(kind,slot)))return;}
                    catch(FileNotFoundException){continue;}
                    var dir=Resolve(kind,slot);
                    if(dir==null)return;
                    roots.Add(dir);
                }
                var rel=kind=="images"?Catalog:Rel(kind);
                foreach(var dir in roots) {
                    if(!ManagedPath(dir,rel))return;
                    var hash=dir==CacheDir || dir==LocalCdnDir?
                        Manifest(File.ReadAllText(Path.Combine(dir,"manifest.json")))[rel]:
                        Path.GetFileName(dir)[(kind.Length+1)..];
                    var bytes=ReadVerified(Path.Combine(dir,rel),hash);
                    if(bytes==null)return;
                    if(kind=="images") {
                        foreach(var entry in CheckedImages(Encoding.UTF8.GetString(bytes)))keepShas.Add(entry.Sha256);
                    } else {
                        var data=Display.Read("gacha",bytes);
                        if(EnabledDisplay(data))
                            foreach(var plate in data.GetProperty("plates").EnumerateObject())keepShas.Add(plate.Name);
                    }
                }
            }
        } catch {return;}
        var cutoff=DateTime.UtcNow.AddMinutes(-10);
        foreach(var path in Directory.EnumerateFiles(objects,"*.png")) {
            var sha=Path.GetFileNameWithoutExtension(path);
            if(ValidHash(sha) && !keepShas.Contains(sha) && !IsLink(path) && File.GetLastWriteTimeUtc(path)<cutoff)
                File.Delete(path);
        }
    }
    // Temporary exact-source additions only for the two verified pre-update dictionaries.
    // New dictionaries always supersede the supplement, including removals and review decisions.
    private static void AddKnownTitles(string root,Dictionary<string,string> files,Dictionary<string,string> ui,Dictionary<string,Dictionary<string,Dictionary<string,string>>> api) {
        using var stream=typeof(LilytransStore).Assembly.GetManifestResourceStream("LilyMod.gacha_titles.json");
        if(stream==null)return;
        using var doc=JsonDocument.Parse(stream);
        void Add(string key,Dictionary<string,string> map) {
            var node=doc.RootElement.GetProperty(key);
            var rel="translations/ko/"+key+".json";
            var expected=node.GetProperty("base").GetString();
            if(files!=null ? files[rel]!=expected : !Verified(Path.Combine(root,rel),expected))return;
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
