using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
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
    // Sync is single-writer. A load failure on Unity can arrive during validation
    // or refresh. Acknowledge only the reports seen when that family started.
    private sealed class DamageTracker {
        private long reported,handled;
        internal void Report()=>Interlocked.Increment(ref reported);
        internal long Snapshot()=>Volatile.Read(ref reported);
        internal bool Pending(long seen)=>seen!=Volatile.Read(ref handled);
        internal void Complete(long seen)=>Volatile.Write(ref handled,seen);
    }
    private static readonly DamageTracker imageDamage=new(),plateDamage=new();
    private static volatile HashSet<string> imageHashes=new();
    private static volatile Dictionary<string,FileStamp> plateStamps=new();
    internal static void FlagAssetCorrupted(string hash=null) {
        imageDamage.Report();
        if(hash!=null && plateStamps.ContainsKey(hash))plateDamage.Report();
    }
    internal static void FlagPlateCorrupted(string hash) {
        plateDamage.Report();
        if(imageHashes.Contains(hash))imageDamage.Report();
    }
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
    private static long nextSync=long.MinValue;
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
    private sealed class NewSchemaException : Exception { }
    internal static void RequireSchema(JsonElement data,int supported) {
        if(data.ValueKind!=JsonValueKind.Object || !data.TryGetProperty("schema",out var version) ||
            version.ValueKind!=JsonValueKind.Number || !version.TryGetInt32(out int schema))
            throw new InvalidDataException("schema");
        if(schema>supported)throw new NewSchemaException();
        if(schema!=supported)throw new InvalidDataException("schema");
    }
    private static Dictionary<string,string> Manifest(string json) {
        using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{AllowDuplicateProperties=false});
        var root=doc.RootElement;
        if(root.GetProperty("game").GetString()!="lilyange")throw new InvalidDataException("manifest");
        RequireSchema(root,1);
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
                var bytes=ReadVerified(cache,files[rel])??ReadSeed(rel,files[rel]);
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
        if(!Config.EnableImageTranslation){SetCaption("images disabled");NativeUiPatch.SyncState("images disabled");return;}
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
                if(ImagePatch.LoadFromDisk(ko,sha,entries)) {
                    imageHashes=entries.Select(e=>e.Sha256).ToHashSet();
                    ImageRoot=root;break;
                }
            }catch(Exception e){Log?.Warning("[LILY] skipped image set: "+e.GetType().Name);}
        }
        if(local)Status("local","local");
        else {SetCaption("started");NativeUiPatch.SyncState("started");}
    }
    internal static string ImageFile(string ko,ImageEntry e) {
        if(ko.StartsWith(Sets+Path.DirectorySeparatorChar,StringComparison.Ordinal))return Png(e.Sha256);
        string path=Path.Combine(ko,e.File);
        return File.Exists(path)?path:Png(e.Sha256);
    }
    internal static void TickSync() {
        long now=Environment.TickCount64;
        if(!Online || SyncLifetime.IsCancellationRequested || now<Volatile.Read(ref nextSync)
            || Volatile.Read(ref _syncRunning)!=0 || LimitedUntil(Config.CdnBaseUrl)>now)return;
        Volatile.Write(ref nextSync,now+20*60_000L);
        _=Task.Run(SyncWithRetryAsync);
    }
    // Keep the deadline shared by background workers and interactive story loads.
    // Do not park a retry slot or the Unity thread while waiting for the server.
    private static readonly object LimitGate=new();
    private sealed class Cooldown(long until) {
        internal readonly long Until=until;
        internal bool Probing;
    }
    private static readonly Dictionary<string,Cooldown> Limits=new(StringComparer.Ordinal);
    private static long LimitedUntil(string cdn) {
        lock(LimitGate)return Limits.GetValueOrDefault(cdn.TrimEnd('/'))?.Until??long.MinValue;
    }
    // Reserve only immediately before SendAsync, never while waiting for a retry slot.
    private static Cooldown CheckLimit(string cdn,bool reserve=false) {
        lock(LimitGate) {
            if(!Limits.TryGetValue(cdn,out var limit))return null;
            if(limit.Until>Environment.TickCount64 || limit.Probing)
                throw new HttpRequestException("CDN cooldown",null,System.Net.HttpStatusCode.TooManyRequests);
            if(reserve)limit.Probing=true;
            return limit;
        }
    }
    private static void EndProbe(string cdn,Cooldown probe,bool success) {
        if(probe==null)return;
        lock(LimitGate) {
            // A concurrent response may already have installed a newer deadline.
            if(Limits.GetValueOrDefault(cdn)!=probe)return;
            if(success)Limits.Remove(cdn);
            else Limits[cdn]=new(Environment.TickCount64+30_000L);
        }
    }
    private static void ObserveLimit(string cdn,HttpResponseMessage response) {
        if((int)response.StatusCode is not (429 or 503))return;
        var value=response.Headers.RetryAfter;
        var wait=value?.Delta ?? (value?.Date-(response.Headers.Date??DateTimeOffset.UtcNow));
        if(wait is not {TotalMilliseconds: >0})return;
        var now=Environment.TickCount64;
        // Absolute dates without server time depend on the device clock.
        long ceiling=value.Date.HasValue && !response.Headers.Date.HasValue ? 30*60_000L : 24*60*60_000L;
        var until=now+Math.Clamp((long)Math.Ceiling(wait.Value.TotalMilliseconds),30_000L,ceiling);
        string key=cdn.TrimEnd('/');
        lock(LimitGate) {
            if(!Limits.TryGetValue(key,out var old) || until>old.Until)Limits[key]=new(until);
        }
    }
    // Story loads are interactive. Bulk image retries must never consume their slots.
    private static readonly SemaphoreSlim ImageRetries=new(2,2), StoryRetries=new(2,2);
    private static readonly TimeSpan BodyIdle=TimeSpan.FromSeconds(30);
    private static readonly TimeSpan FileBackoff=TimeSpan.FromMilliseconds(1500);
    private static bool Transient(Exception error) {
        bool socket=false;
        for(Exception cause=error;cause!=null;cause=cause.InnerException) {
            if(cause is System.Security.Authentication.AuthenticationException)return false;
            socket|=cause is System.Net.Sockets.SocketException;
        }
        return error switch {
            HttpRequestException {StatusCode: { } code} => (int)code is 408 or 502 or 503 or 504,
            HttpRequestException {HttpRequestError:HttpRequestError.SecureConnectionError} tls =>
                tls.InnerException is IOException || socket,
            HttpRequestException http => http.HttpRequestError is HttpRequestError.ConnectionError
                or HttpRequestError.NameResolutionError or HttpRequestError.ResponseEnded
                or HttpRequestError.HttpProtocolError || http.InnerException is System.Net.Sockets.SocketException,
            IOException or TimeoutException or OperationCanceledException => true,
            _ => false
        };
    }
    private static int InitialCapacity(long? size,int maximum) =>
        size is >0 and <=16777216 && size<=maximum ? (int)size.Value : 0;
    private static byte[] ExactBytes(MemoryStream stream) =>
        stream.TryGetBuffer(out var part) && part.Offset==0 && part.Count==stream.Length &&
        part.Array.Length==part.Count ? part.Array : stream.ToArray();
    private static string AssetLabel(string path) {
        if (path=="manifest.json" || CoreFiles.Contains(path) || path==Catalog ||
            path is "translations/ko/display/news.json" or "translations/ko/display/gacha.json"
            or "translations/ko/display/fortune.json")return path;
        if(path.StartsWith("translations/ko/scenarios/",StringComparison.Ordinal))return "scenario/"+Sha256Hex(path)[..12];
        return "asset/"+Sha256Hex(path)[..12];
    }
    private static void TraceFailure(string path,string stage,int attempt,long start,long bytes,
                                     Exception error,bool retry,int http=0) {
        var cause=error.GetBaseException();
        string detail=cause is System.Net.Sockets.SocketException socket?socket.SocketErrorCode.ToString()
            :error is HttpRequestException request?request.HttpRequestError.ToString():cause.GetType().Name;
        Log?.Warning($"[LILY-CDN] file={AssetLabel(path)} stage={stage} try={attempt} elapsed_ms={Environment.TickCount64-start} bytes={bytes} http={http} error={error.GetType().Name} cause={detail} retry={retry}");
    }
    private static async Task<byte[]> Download(string path,string hash,CancellationToken token) {
        string cdn=Config.CdnBaseUrl.TrimEnd('/');
        var slots=path.StartsWith("translations/ko/scenarios/",StringComparison.Ordinal)?StoryRetries:
            path.EndsWith(".png",StringComparison.OrdinalIgnoreCase)?ImageRetries:null;
        for(int attempt=1; ;attempt++) {
            token.ThrowIfCancellationRequested();
            CheckLimit(cdn);
            if(attempt>1 && slots!=null)await slots.WaitAsync(token).ConfigureAwait(false);
            long start=Environment.TickCount64,received=0;
            int http=0;
            string stage="headers";
            Cooldown probe=null;
            try {
                var query=hash??DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();
                using var req=new HttpRequestMessage(HttpMethod.Get,cdn+"/"+path+"?v="+query);
                req.Headers.CacheControl=new System.Net.Http.Headers.CacheControlHeaderValue{NoCache=true};
                token.ThrowIfCancellationRequested();
                probe=CheckLimit(cdn,reserve:true);
                using var res=await Http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
                http=(int)res.StatusCode;
                ObserveLimit(cdn,res);
                // The path can be missing on a responsive host. Release only
                // our probe. EnsureSuccessStatusCode still rejects the 404.
                if(res.IsSuccessStatusCode || http==404) {
                    EndProbe(cdn,probe,true);
                    probe=null;
                }
                res.EnsureSuccessStatusCode();
                stage="body";
                int maximum=(hash==null?2:32)*1024*1024;
                if(res.Content.Headers.ContentLength>maximum)throw new InvalidDataException("size");
                if(Config.EnableDebugLog && CoreFiles.Contains(path))
                    Log?.Msg($"[LILY-CDN] file={AssetLabel(path)} body start try={attempt}");
                using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);
                using var ms=new MemoryStream(InitialCapacity(res.Content.Headers.ContentLength,maximum));
                var buffer=new byte[65536];
                try {
                    idle.CancelAfter(BodyIdle);
                    using var stream=await res.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
                    while(true) {
                        var n=await stream.ReadAsync(buffer,idle.Token).ConfigureAwait(false);
                        idle.Token.ThrowIfCancellationRequested();
                        if(n==0)break;
                        idle.CancelAfter(BodyIdle);
                        received+=n;
                        if(received>maximum)throw new InvalidDataException("size");
                        ms.Write(buffer,0,n);
                    }
                } catch(Exception ex) when(idle.IsCancellationRequested && !token.IsCancellationRequested
                                          && ex is OperationCanceledException or IOException) {
                    throw new TimeoutException("body idle",ex);
                }
                token.ThrowIfCancellationRequested();
                stage="digest";
                var data=ExactBytes(ms);
                if(hash!=null && !Sha256BytesHex(data).Equals(hash,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("digest");
                if(attempt>1)Log?.Msg($"[LILY-CDN] recovered file={AssetLabel(path)} bytes={received} try={attempt}");
                return data;
            } catch(Exception ex) {
                token.ThrowIfCancellationRequested();
                bool retry=probe==null && attempt==1 && stage!="digest" && Transient(ex) && LimitedUntil(cdn)<=Environment.TickCount64;
                TraceFailure(path,stage,attempt,start,received,ex,retry,http);
                if(!retry)throw;
            } finally {
                EndProbe(cdn,probe,false);
                if(attempt>1)slots?.Release();
            }
            await Task.Delay(FileBackoff,token).ConfigureAwait(false);
        }
    }
    private static async Task StageCore(Dictionary<string,string> files,byte[] raw,CancellationToken token) {
        token.ThrowIfCancellationRequested();
        var dir=CoreDir(files);
        var old=CoreRoot;
        var oldFont=FontFilePath;
        bool? sameFont=null;
        var changed=false;
        foreach(var rel in CoreFiles) {
            token.ThrowIfCancellationRequested();
            var dst=Path.Combine(dir,rel);
            var hash=files[rel];
            long start=Environment.TickCount64;
            string phase="cache-read";
            byte[] bytes=null;
            try {
                if(old==dir ? VerifiedCore(dst,hash) : Verified(dst,hash))continue;
                changed=true;
                foreach(var root in new[]{old,CacheDir}) {
                    if(root==null)continue;
                    var prior=Path.Combine(root,rel);
                    bytes=prior==dst?null:ReadVerified(prior,hash);
                    if(prior==oldFont)sameFont=bytes!=null;
                    if(bytes!=null)break;
                }
                if(bytes==null) {
                    phase="transfer";
                    bytes=await Download(rel,hash,token);
                }
                token.ThrowIfCancellationRequested();
                phase="cache-write";
                AtomicWriteBytes(dst,bytes);
            }catch(Exception ex) when(phase!="transfer" && !token.IsCancellationRequested){
                TraceFailure(rel,phase,1,start,bytes?.Length??0,ex,false);
                throw;
            }
        }
        token.ThrowIfCancellationRequested();
        if(!changed && old==dir && Resolve("core","active")==dir) {
            var stored=Path.Combine(dir,"manifest.json");
            if(!Verified(stored,Sha256BytesHex(raw)))AtomicWriteBytes(stored,raw);
            return;
        }
        var activate=PrepareCore(dir,files);
        // PrepareCore has verified the staged font. Reuse the old font comparison if made above.
        var fontChanged=!(sameFont ?? (oldFont==Path.Combine(dir,CoreFiles.Last()) ||
            Verified(oldFont,files[CoreFiles.Last()])));
        token.ThrowIfCancellationRequested();
        AtomicWriteBytes(Path.Combine(dir,"manifest.json"),raw);
        Commit("core",dir,old);
        activate();
        if(fontChanged)PendingFontReload=true;
        Log?.Msg("[LILY] core active "+Path.GetFileName(dir));
    }
    internal static List<ImageEntry> CheckedImages(string json)=>CheckedImages(json,out _);
    private static List<ImageEntry> CheckedImages(string json,out Dictionary<string,(int w,int h,int size)> specs) {
        try {return ParseImages(json,out specs);}
        catch(Exception e) when(e is KeyNotFoundException or InvalidOperationException or FormatException) {
            throw new InvalidDataException("image catalog fields",e);
        }
    }
    private static List<ImageEntry> ParseImages(string json,out Dictionary<string,(int w,int h,int size)> specs) {
        using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{AllowDuplicateProperties=false});
        RequireSchema(doc.RootElement,1);
        if(!doc.RootElement.TryGetProperty("images",out var images) ||
            images.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object))
            throw new InvalidDataException("image catalog");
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
    // Android arm64 bionic sys/stat.h. A last-write timestamp and length alone cannot
    // detect a replacement whose timestamp was restored. Decline reuse on other ABIs.
    [StructLayout(LayoutKind.Explicit,Size=256)]
    private struct ArmStat {
        [FieldOffset(0)] public ulong Device;
        [FieldOffset(8)] public ulong Inode;
        [FieldOffset(16)] public uint Mode;
        [FieldOffset(48)] public long Size;
        [FieldOffset(88)] public long Modified;
        [FieldOffset(96)] public long ModifiedNs;
        [FieldOffset(104)] public long Changed;
        [FieldOffset(112)] public long ChangedNs;
    }
    [DllImport("libc.so",EntryPoint="lstat",ExactSpelling=true)]
    private static extern int ReadStat([MarshalAs(UnmanagedType.LPUTF8Str)]string path,out ArmStat stat);
    private readonly record struct Revision(ulong Device,ulong Inode,long Size,long Modified,long ModifiedNs,long Changed,long ChangedNs);
    private static bool statAvailable=RuntimeInformation.ProcessArchitecture==Architecture.Arm64 &&
        (OperatingSystem.IsAndroid() || OperatingSystem.IsLinux()) && Directory.Exists("/system/bin");
    private static Revision RevisionOf(string path) {
        if(!statAvailable)return default;
        try {
            if(ReadStat(path,out var s)!=0 || (s.Mode&0xf000)!=0x8000 || s.Inode==0 || s.Size<=0 ||
               s.Modified<=0 || s.Changed<=0 || s.ChangedNs is <=0 or >=1000000000 ||
               s.ModifiedNs is <0 or >=1000000000)return default;
            return new(s.Device,s.Inode,s.Size,s.Modified,s.ModifiedNs,s.Changed,s.ChangedNs);
        }catch(Exception e)when(e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException){
            statAvailable=false;
            return default;
        }
    }
    private sealed record Proof(string Hash,Revision File,(int,int,int) Spec,long Time);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,Proof> Proofs=new();
    private static bool Reusable(string path,string hash,Revision file,(int,int,int) spec=default) =>
        file!=default && Proofs.TryGetValue(path,out var prior) && prior.File==file &&
        prior.Hash==hash && prior.Spec==spec && Environment.TickCount64-prior.Time is >=0 and <3600000;
    private static void Remember(string path,string hash,Revision file,(int,int,int) spec=default) {
        if(file==default || RevisionOf(path)!=file)return;
        if(Proofs.Count>=2048)Proofs.Clear();
        Proofs[path]=new(hash,file,spec,Environment.TickCount64);
    }
    private static bool VerifiedCore(string path,string hash) {
        var file=RevisionOf(path);
        if(Reusable(path,hash,file))return true;
        if(!Verified(path,hash))return false;
        Remember(path,hash,file);
        return true;
    }
    private static bool VerifiedImage(string path,string hash,(int w,int h,int size) spec,out FileStamp stamp,bool fresh=false,bool forceVerify=false) {
        stamp=default;
        if(!File.Exists(path))return false;
        var file=RevisionOf(path);
        if(!fresh && !forceVerify && Reusable(path,hash,file,spec)) {
            stamp=new(path,file.Size,default,file);
            return true;
        }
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
            Remember(path,hash,file,spec);
            return true;
        }finally{System.Buffers.ArrayPool<byte>.Shared.Return(buffer);}
    }
    private readonly record struct FileStamp(string Path,long Length,DateTime Time,Revision Revision);
    private static FileStamp ImageStamp(string path) {
        var revision=RevisionOf(path);
        if(revision!=default)return new(path,revision.Size,default,revision);
        var file=new FileInfo(path);
        return new(path,file.Length,file.LastWriteTimeUtc,default);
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
        var seen=imageDamage.Snapshot();
        bool forceVerify=imageDamage.Pending(seen);
        token.ThrowIfCancellationRequested();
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
        if(!forceVerify && ImageRoot==dir && Resolve("images","active")==dir && cached!=null &&
            objects.All(e=>HasValidObjectMeta(Png(e.Sha256),specs[e.Sha256])))return;
        var stamps=new FileStamp[objects.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0,objects.Length),new ParallelOptions{MaxDegreeOfParallelism=4,CancellationToken=token},
            async (i,ct)=>{
                var e=objects[i];
                var target=Png(e.Sha256);
                if(VerifiedImage(target,e.Sha256,specs[e.Sha256],out stamps[i],forceVerify:forceVerify))return;
                string rel="translations/ko/"+e.File;
                var old=Path.Combine(CacheDir,rel);
                var bytes=ReadVerified(old,e.Sha256)??await Download(rel,e.Sha256,ct);
                CheckPng(bytes,specs[e.Sha256]);
                AtomicWriteBytes(target,bytes);
                if(!VerifiedImage(target,e.Sha256,specs[e.Sha256],out stamps[i],fresh:true))
                    throw new InvalidDataException("staged object");
                Interlocked.Increment(ref repaired);
            });
        token.ThrowIfCancellationRequested();
        var request=new ImageInstall(dir,sha,token,stamps,entries);
        if(repaired==0 && ImageRoot==dir && Verified(file,sha) && Resolve("images","active")==dir) {
            if(request.Changed)throw new InvalidDataException("active images changed");
            imageDamage.Complete(seen);
            return;
        }
        AtomicWriteBytes(file,data);
        if(Interlocked.CompareExchange(ref imageInstall,request,null)!=null)
            throw new InvalidOperationException("image activation pending");
        PendingImageReload=true;
        try {await request.Switch.WaitAsync().ConfigureAwait(false);}
        finally {Interlocked.CompareExchange(ref imageInstall,null,request);}
        imageHashes=specs.Keys.ToHashSet();
        imageDamage.Complete(seen);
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
    // Called only after a successful sync with no outstanding core writer.
    // Incomplete core sets are reusable. Leave fresh files (including interrupted moves) alone.
    private static bool StaleCore(string folder) {
        var cutoff=DateTime.UtcNow.AddDays(-1);
        if(Directory.GetLastWriteTimeUtc(folder)>=cutoff)return false;
        bool found=false;
        foreach(var rel in CoreFiles) {
            var path=Path.Combine(folder,rel);
            if(!File.Exists(path))continue;
            if(File.GetLastWriteTimeUtc(path)>=cutoff)return false;
            found=true;
        }
        return found;
    }
    private static void TrimCompletedSets() {
        if(IsLink(CacheDir) || IsLink(Sets))return;
        // Check the rollback sets *before* retiring any older generation.
        bool canPrune=ImageRoot!=null || !Config.EnableImageTranslation;
        HashSet<string> objects=canPrune ? RetainedObjects() : null;
        var live=DisplayRoots.Values.Select(v=>v.dir).Append(CoreRoot).Append(ImageRoot)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(string kind in new[]{"core","images","gacha","news","fortune"}) {
            if(canPrune && objects==null && kind is "images" or "gacha")continue;
            var active=Resolve(kind,"active");
            var previous=Resolve(kind,"previous");
            if(active==null)continue;
            live.Add(active);
            if(previous!=null)live.Add(previous);
            // A missing or unreadable previous pointer is not proof that a completed
            // set is disposable. Only stale, uncommitted core files can be pruned.
            else if(kind!="core")continue;
            var marker=kind=="core"?"manifest.json":kind=="images"?Catalog:Rel(kind);
            var files=kind=="core"?CoreFiles.Append(marker).ToArray():new[]{marker};
            foreach(string folder in Directory.EnumerateDirectories(Sets,kind+"-*")) {
                if(live.Contains(folder) || !ValidHash(Path.GetFileName(folder)[(kind.Length+1)..]))continue;
                if(files.Any(rel=>!ManagedPath(folder,rel)))continue;
                if(File.Exists(Path.Combine(folder,marker))) {
                    if(previous==null)continue;
                } else if(kind!="core" || !StaleCore(folder))continue;
                foreach(var rel in files) {
                    var file=Path.Combine(folder,rel);
                    if(File.Exists(file))File.Delete(file);
                }
                foreach(var rel in new[]{"translations/ko/display","translations/ko","translations","fonts",""}) {
                    try {
                        var path=Path.Combine(folder,rel);
                        if(Directory.Exists(path) && ManagedPath(folder,rel))Directory.Delete(path,false);
                    } catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        if(objects!=null)PruneUnusedObjects(objects);
    }
    // One small, verified rollback catalog per family, never a second copy of its PNGs.
    // An unreadable file is not evidence of corruption. A repair must match the
    // retained pointer and is followed by a separate cleanup pass on the next sync.
    private static byte[] ReadRetained(string path,string hash) {
        try {
            using var input=File.OpenRead(path);
            var size=input.Length;
            if(size is <=0 or >=33554432)return null;
            var bytes=new byte[(int)size];
            input.ReadExactly(bytes);
            if(input.Length!=size)throw new IOException("catalog changed during read");
            return Sha256BytesHex(bytes)==hash?bytes:null;
        } catch(FileNotFoundException){return null;}
          catch(DirectoryNotFoundException){return null;}
    }
    private static HashSet<string> RetainedObjects() {
        var keepShas=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Finish validating every retained catalog before considering any deletion.
        try {
            foreach(var kind in new[]{"images","gacha"}) {
                var roots=new HashSet<string>();
                var loaded=kind=="images"?ImageRoot:DisplayRoots.GetValueOrDefault("gacha").dir;
                if(loaded!=null)roots.Add(loaded);
                string previous=null;
                foreach(var slot in new[]{"active","previous"}) {
                    var pointer=Pointer(kind,slot);
                    try {if(IsLink(pointer))return null;}
                    catch(FileNotFoundException){continue;}
                    if(new FileInfo(pointer).Length>256)return null;
                    var id=Encoding.ASCII.GetString(File.ReadAllBytes(pointer));
                    if(!ValidHash(id)) {
                        if(slot!="previous")return null;
                        // No guessing a replacement pointer. Protect all readable candidates.
                        foreach(var candidate in Directory.EnumerateDirectories(Sets,kind+"-*"))
                            if(ValidHash(Path.GetFileName(candidate)[(kind.Length+1)..]))roots.Add(candidate);
                        continue;
                    }
                    var dir=Path.Combine(Sets,kind+"-"+id);
                    if(slot=="previous")previous=dir;
                    roots.Add(dir);
                }
                var rel=kind=="images"?Catalog:Rel(kind);
                foreach(var dir in roots) {
                    // Walk from the existing sets root even if the entire previous directory is missing.
                    bool prior=dir==previous;
                    string relative=Path.GetFileName(dir)+"/"+rel;
                    if(!(prior?ManagedPath(Sets,relative):ManagedPath(dir,rel)))return null;
                    var hash=dir==CacheDir || dir==LocalCdnDir?
                        Manifest(File.ReadAllText(Path.Combine(dir,"manifest.json")))[rel]:
                        Path.GetFileName(dir)[(kind.Length+1)..];
                    var file=Path.Combine(dir,rel);
                    var copy=Pointer(kind,"rollback");
                    bool reserve=prior && dir!=loaded && Resolve(kind,"active") is string active && dir!=active
                        && ManagedPath(Sets,Path.GetFileName(copy));
                    var bytes=ReadRetained(file,hash);
                    bool repair=bytes==null;
                    if(repair && (!reserve || (bytes=ReadRetained(copy,hash))==null))return null;
                    if(kind=="images") {
                        foreach(var entry in CheckedImages(Encoding.UTF8.GetString(bytes)))keepShas.Add(entry.Sha256);
                    } else {
                        var data=Display.Read("gacha",bytes);
                        if(EnabledDisplay(data))
                            foreach(var plate in data.GetProperty("plates").EnumerateObject())keepShas.Add(plate.Name);
                    }
                    if(repair) {
                        // Restore metadata only. Restore() still checks referenced objects and withdrawals.
                        if(ManagedPath(Sets,relative) && !IsLink(Pointer(kind,"previous")) &&
                           !IsLink(Pointer(kind)) && Resolve(kind,"previous")==dir &&
                           Resolve(kind,"active") is string current && current!=dir)
                            AtomicWriteBytes(file,bytes);
                        return null;
                    }
                    if(reserve && !Verified(copy,hash))AtomicWriteBytes(copy,bytes);
                }
            }
        } catch(Exception e) {
            Log?.Warning("[LILY] object cleanup postponed: "+e.GetType().Name);
            return null;
        }
        return keepShas;
    }
    private static void PruneUnusedObjects(HashSet<string> keepShas) {
        var objects=Path.Combine(CacheDir,"objects");
        if(!Directory.Exists(objects) || IsLink(objects))return;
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
    private static bool confirmedThisRun;
    internal static volatile string SyncCaption="";
    private static void SetCaption(string phase) {
        SyncCaption=phase switch {
            "started"=>"번역 갱신 중", "checking"=>"번역 업데이트 확인 중",
            "cached"=>"기존 번역 사용 중", "partial"=>"번역 일부 갱신", "current"=>"번역 최신 상태",
            "local"=>"로컬 번역 사용", "images disabled"=>"이미지 번역 꺼짐", _=>"번역 갱신 대기"
        };
    }
    // The receipt describes this launch. A failed periodic check alone does not undo a
    // confirmed sync, but a known update that fails must supersede the old receipt.
    private static void Status(string status,string phase,bool preserveReceipt=false,string reason=null) {
        bool images=Config.EnableImageTranslation;
        SetCaption(!images && phase=="current"?"images disabled":phase);
        if(reason!=null)SyncCaption=reason switch {
            "schema"=>"모드 업데이트 필요",
            "authentication"=>"시간·인증서 확인",
            "space"=>"저장 공간 확보 필요",
            "write"=>"번역 저장 실패",
            "invalid"=>"번역 자료 확인 필요",
            "network" when phase=="deferred"=>"네트워크 연결 대기",
            _=>SyncCaption
        };
        if(!preserveReceipt)
            NativeUiPatch.SyncState(!images && phase=="current"?"images disabled":status);
        try {
            var now=DateTime.UtcNow.ToString("O");
            if(status=="current")lastGood=now;
            AtomicWriteBytes(Path.Combine(RootDir,"translation-status.json"),JsonSerializer.SerializeToUtf8Bytes(new {
                mod=LilyModCore.ModVersion,utc=now,lastGood,status,phase,reason,imagesEnabled=images,
                core=Path.GetFileName(CoreRoot),images=Path.GetFileName(ImageRoot)
            }));
        } catch { }
    }
    private sealed class SyncCycle {
        public bool Applied;
        public bool KnownFailure;
        public string Reason;
        public void Observe(Exception e) {
            if(Reason=="schema")return;
            for(var cause=e;cause!=null;cause=cause.InnerException) {
                if(cause is NewSchemaException){Reason="schema";return;}
                if(cause is System.Security.Authentication.AuthenticationException){Reason="authentication";return;}
                if(cause.Data["LilyMod.Write"] is string write){Reason=write;return;}
            }
            if(Reason is "authentication" or "write" or "space")return;
            // Server pressure affects status only. Do not enable short file retries for 429/500.
            if(e is HttpRequestException {StatusCode: System.Net.HttpStatusCode.TooManyRequests or System.Net.HttpStatusCode.InternalServerError}) {
                if(Reason!="invalid")Reason="network";
            }
            else if(e is InvalidDataException or JsonException || e is HttpRequestException {StatusCode:not null} && !Transient(e))
                Reason="invalid";
            else if(Reason!="invalid")Reason=Transient(e)?"network":"apply";
        }
    }
    private static async Task<bool> SyncFromCdnAsync(CancellationToken cancellationToken,SyncCycle cycle=null) {
        cycle??=new();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromMinutes(8));
        var token=limit.Token;
        string issue="";
        bool gotManifest=false,parsed=false;
        var core=CoreRoot;
        var images=ImageRoot;
        var display=DisplayRoots.ToDictionary(e=>e.Key,e=>e.Value.dir);
        try {
            var raw=await Download("manifest.json",null,token);
            gotManifest=true;
            var files=Manifest(Encoding.UTF8.GetString(raw));
            parsed=true;
            try {await StageCore(files,raw,token);}
            catch(Exception e) when(!token.IsCancellationRequested){cycle.Observe(e);issue="core:"+e.GetType().Name;}
            token.ThrowIfCancellationRequested();
            issue+=await StageDisplay(files,token,cycle.Observe);
            token.ThrowIfCancellationRequested();
            if(Config.EnableImageTranslation) {
                try {await StageImages(files,token);}
                catch(Exception e) when(!token.IsCancellationRequested){cycle.Observe(e);issue+=" images:"+e.GetType().Name;}
            }
            token.ThrowIfCancellationRequested();
        } catch(Exception ex) {
            if(cancellationToken.IsCancellationRequested)return false;
            cycle.Observe(ex);
            if(gotManifest && !parsed && cycle.Reason!="schema")cycle.Reason="invalid";
            issue+=limit.IsCancellationRequested?" timeout":(parsed?" stage:":"manifest:")+ex.GetType().Name;
        }
        if(cancellationToken.IsCancellationRequested)return false;
        cycle.Applied|=core!=CoreRoot || images!=ImageRoot ||
            DisplayRoots.Any(e=>display.GetValueOrDefault(e.Key)!=e.Value.dir);
        if(issue.Length!=0) {
            Log?.Warning("[LILY] deferred "+issue);
            cycle.KnownFailure|=gotManifest || cycle.Reason!="network";
            if(cycle.KnownFailure)confirmedThisRun=false;
            Status(issue,cycle.Applied?"partial":CoreReady?"cached":"deferred",confirmedThisRun,cycle.Reason);
            return false;
        }
        Log?.Msg("[LILY] CDN current");
        try {TrimCompletedSets();}catch{Log?.Warning("[LILY] cache cleanup postponed");}
        if(cancellationToken.IsCancellationRequested)return false;
        confirmedThisRun=true;
        Status("current","current");
        return true;
    }
}
