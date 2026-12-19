using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace LilyMod
{
    public sealed class ImageEntry
    {
        public string Key;
        public string Kind;   // "sprite" or "texture"
        public string Name;
        public string Url;    // exact public image URL for TextureAssetsManager routes
        public int Width;
        public int Height;
        public string File;   // relative to translations/ko/, e.g. "images/logo.png"
        public string Sha256;
        public int Bytes;
        public string[] Children;
        public float[] Bounds;
        public string PathSuffix;
        public int GroupSize;
    }

    public static class ImagePatch
    {
        private static readonly Dictionary<string, (string path,string sha)> Payloads = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, Texture2D> Textures = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, Sprite> Sprites = new(StringComparer.Ordinal);
        private static readonly Dictionary<int, Sprite> HitSources = new();
        private static bool shapeHook;
        private static readonly HashSet<string> AppliedKeys = new(StringComparer.Ordinal);
        private static readonly HashSet<string> UrlMisses = new(StringComparer.Ordinal);
        private static string LoadedCatalogSha;
        private static readonly Dictionary<string, List<ImageEntry>> Scoped = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, List<ImageEntry>> Sequences = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, ImageEntry> PhraseGroups = new(StringComparer.Ordinal);

        [ThreadStatic]
        private static bool _applying;

        public static void Apply(HarmonyLib.Harmony harmony)
        {
            try
            {
                var setSprite = AccessTools.PropertySetter(typeof(Image), "sprite");
                if (setSprite != null)
                    harmony.Patch(setSprite, prefix: new HarmonyMethod(typeof(ImagePatch), nameof(SetSpritePrefix)));

                var setOverride = AccessTools.PropertySetter(typeof(Image), "overrideSprite");
                if (setOverride != null)
                    harmony.Patch(setOverride, prefix: new HarmonyMethod(typeof(ImagePatch), nameof(SetSpritePrefix)));

                try {
                harmony.Patch(AccessTools.Method(typeof(Il2Cpp.ButtonShape), "IsRaycastLocationValid"),
                    prefix: new HarmonyMethod(typeof(ImagePatch), nameof(ButtonShapePrefix)),
                    finalizer: new HarmonyMethod(typeof(ImagePatch), nameof(ButtonShapeFinalizer)));
                shapeHook=true;
                } catch { LilytransStore.Log?.Warning("[LILY-IMG] Shape hook unavailable. Keeping original sprites."); }

                var imgEnable = AccessTools.Method(typeof(Image), "OnEnable");
                if (imgEnable != null)
                    harmony.Patch(imgEnable, postfix: new HarmonyMethod(typeof(ImagePatch), nameof(ImageOnEnablePostfix)));

                var setTex = AccessTools.PropertySetter(typeof(RawImage), "texture");
                if (setTex != null)
                    harmony.Patch(setTex, prefix: new HarmonyMethod(typeof(ImagePatch), nameof(SetTexturePrefix)));

                // RawImage inherits OnEnable from MaskableGraphic and does not declare its own override
                // in IL2CPP interop. Patch the declaring method and filter safely via TryCast<RawImage>().
                var maskableEnable = AccessTools.Method(typeof(MaskableGraphic), "OnEnable");
                if (maskableEnable != null)
                    harmony.Patch(maskableEnable, postfix: new HarmonyMethod(typeof(ImagePatch), nameof(MaskableGraphicOnEnablePostfix)));

                LilytransStore.Log?.Msg("[LILY-IMG] Sprite, URL, phrase and scoped image hooks registered.");
                ApplyUrlHooks(harmony);
            }
            catch (Exception ex)
            {
                LilytransStore.Log?.Warning($"[LILY-IMG] Apply failed: {ex.Message}");
            }
        }

        public static List<ImageEntry> ParseCatalog(string json)
        {
            var entries = new List<ImageEntry>();
            if (string.IsNullOrWhiteSpace(json)) return entries;
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return entries;
                if (!root.TryGetProperty("images", out var imgs)) return entries;

                void ParseOne(string keyHint, JsonElement el)
                {
                    if (el.ValueKind != JsonValueKind.Object) return;
                    string kind = el.TryGetProperty("kind", out var kd) && kd.ValueKind == JsonValueKind.String ? kd.GetString() : "sprite";
                    string name = el.TryGetProperty("name", out var nm) && nm.ValueKind == JsonValueKind.String ? nm.GetString() : "";
                    string url = el.TryGetProperty("url", out var ur) && ur.ValueKind == JsonValueKind.String ? ur.GetString() : "";
                    int w = el.TryGetProperty("width", out var wd) && wd.ValueKind == JsonValueKind.Number ? wd.GetInt32() : 0;
                    int h = el.TryGetProperty("height", out var ht) && ht.ValueKind == JsonValueKind.Number ? ht.GetInt32() : 0;
                    string file = el.TryGetProperty("file", out var fl) && fl.ValueKind == JsonValueKind.String ? fl.GetString() : "";
                    string sha = el.TryGetProperty("sha256", out var sh) && sh.ValueKind == JsonValueKind.String ? sh.GetString() : "";
                    int bytes = el.TryGetProperty("bytes", out var bt) && bt.ValueKind == JsonValueKind.Number ? bt.GetInt32() : 0;
                    if (string.IsNullOrEmpty(file)) return;
                    string key = !string.IsNullOrEmpty(keyHint) && keyHint.Contains(':')
                        ? keyHint
                        : !string.IsNullOrEmpty(url) ? UrlKey(url) : $"{kind}:{name}:{w}x{h}";
                    entries.Add(new ImageEntry
                    {
                        Key = key,
                        PathSuffix = el.TryGetProperty("path", out var path) ? path.GetString() : null,
                        GroupSize = el.TryGetProperty("group_size", out var group) ? group.GetInt32() : 0,
                        Kind = kind,
                        Name = name,
                        Url = url,
                        Width = w,
                        Height = h,
                        File = file.Replace('\\', '/').TrimStart('/'),
                        Sha256 = sha?.ToLowerInvariant() ?? "",
                        Bytes = bytes,
                        Children = el.TryGetProperty("children", out var children) ? children.EnumerateArray().Select(x => x.GetString()).ToArray() : null,
                        Bounds = el.TryGetProperty("bounds", out var bounds) ? bounds.EnumerateArray().Select(x => x.GetSingle()).ToArray() : null,
                    });
                }

                if (imgs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in imgs.EnumerateArray()) ParseOne(null, el);
                }
                else if (imgs.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in imgs.EnumerateObject()) ParseOne(prop.Name, prop.Value);
                }
            }
            catch (Exception ex)
            {
                LilytransStore.Log?.Warning($"[LILY-IMG] ParseCatalog failed: {ex.Message}");
            }
            return entries;
        }

        public static bool LoadFromDisk(string koDir)
        {
            var catalog=Path.Combine(koDir,"images.json");
            var hash=LilytransStore.Sha256FileHex(catalog);
            var entries=LilytransStore.CheckedImages(File.ReadAllText(catalog));
            var ready=new Dictionary<string,(string path,string sha)>(StringComparer.Ordinal);
            foreach(var e in entries) {
                var file=LilytransStore.ImageFile(koDir,e);
                if(!File.Exists(file))return false;
                ready[e.Key]=(file,e.Sha256);
                if(!string.IsNullOrEmpty(e.Url))ready[UrlKey(e.Url)]=(file,e.Sha256);
            }
            if(hash!=LoadedCatalogSha) {
                foreach(var key in Sprites.Keys.Where(x=>Sprites[x]==null).ToArray())Sprites.Remove(key);
                foreach(var key in Textures.Keys.Where(x=>Textures[x]==null).ToArray())Textures.Remove(key);
                foreach(var key in HitSources.Keys.Where(x=>HitSources[x]==null).ToArray())HitSources.Remove(key);
            }
            Payloads.Clear();PhraseGroups.Clear();Scoped.Clear();Sequences.Clear();Waiting.Clear();
            foreach (var e in entries)
            {
                if (e.Kind!="scoped" || string.IsNullOrEmpty(e.PathSuffix) || e.GroupSize<1 || e.GroupSize>32) continue;
                int split=e.PathSuffix.LastIndexOf('/');
                if (split<1 || e.PathSuffix.IndexOf('/')==split) continue;
                if (!Scoped.TryGetValue(e.Name,out var routes)) Scoped[e.Name]=routes=new();
                routes.Add(e);
                if (e.GroupSize==1) continue;
                var owner=e.PathSuffix[..split];
                if (!Sequences.TryGetValue(owner,out var group)) Sequences[owner]=group=new();
                group.Add(e);
            }
            foreach(var kv in ready)Payloads[kv.Key]=kv.Value;
            foreach(var e in entries)
                if(e.Kind=="phrase" && e.Children?.Length>0 && e.Bounds?.Length==4)PhraseGroups[e.Name]=e;
            LoadedCatalogSha=hash;
            LilytransStore.Log?.Msg($"[LILY-IMG] Active: {entries.Count} bindings {hash}");
            return true;
        }

        public static void RefreshActiveImages()
        {
            if (Payloads.Count == 0) return;
            try
            {
                foreach (var img in Object.FindObjectsOfType<Image>())
                    ImageOnEnablePostfix(img);
                foreach (var raw in Object.FindObjectsOfType<RawImage>())
                    ApplyRawImage(raw);
            }
            catch (Exception ex)
            {
                LilytransStore.Log?.Warning($"[LILY-IMG] RefreshActiveImages failed: {ex.Message}");
            }
        }

        internal static byte[] VerifiedPayload(string key,string hash)
        {
            if(!Payloads.TryGetValue(key,out var item)||item.sha!=hash)return null;
            var bytes=File.ReadAllBytes(item.path);
            return LilytransStore.Sha256BytesHex(bytes)==hash?bytes:null;
        }
        internal static Texture2D MatchedTexture(string key,string hash) =>
            Payloads.TryGetValue(key,out var p)&&p.sha==hash?LoadTexture(key):null;

        private static Texture2D LoadTexture(string key)
        {
            if(!Payloads.TryGetValue(key,out var item))return null;
            string identity=key+"#"+item.sha;
            if(Textures.TryGetValue(identity,out var cached) && cached!=null)return cached;
            byte[] bytes;
            try {
                bytes=File.ReadAllBytes(item.path);
                if(LilytransStore.Sha256BytesHex(bytes)!=item.sha)return null;
            } catch {return null;}

            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!ImageConversion.LoadImage(tex, bytes, true))
            {
                Object.Destroy(tex);
                Payloads.Remove(key);
                return null;
            }
            tex.name = "LilyMod:" + key;
            tex.filterMode = FilterMode.Bilinear;
            tex.wrapMode = TextureWrapMode.Clamp;
            Object.DontDestroyOnLoad(tex);
            Textures[identity] = tex;
            if (AppliedKeys.Count < 30 && AppliedKeys.Add(key))
                LilytransStore.Log?.Msg($"[LILY-IMG] Applied {key.Split('?')[0]}");
            return tex;
        }

        // URL routing avoids ambiguous sprite names on server-delivered banners.
        // Keep the query intact: it can identify a different asset revision.
        private static string UrlKey(string url)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
                return "url:" + uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.UriEscaped);
            return "url:" + (url ?? "");
        }

        private static void ApplyUrlHooks(HarmonyLib.Harmony harmony)
        {
            var manager = AccessTools.TypeByName("Il2Cpp.TextureAssetsManager");
            if (manager == null)
            {
                LilytransStore.Log?.Warning("[LILY-IMG] TextureAssetsManager unavailable; URL image hooks skipped.");
                return;
            }
            int count = 0;
            foreach (var method in AccessTools.GetDeclaredMethods(manager))
            {
                var args = method.GetParameters();
                if (method.Name == "GetTexture" && args.Length == 2 && args[0].ParameterType == typeof(string))
                {
                    string prefix = args[1].ParameterType == typeof(Il2CppSystem.Action<Texture2D>)
                        ? nameof(GetTexture2DUrlPrefix)
                        : args[1].ParameterType == typeof(Il2CppSystem.Action<Texture>) ? nameof(GetTextureUrlPrefix) : null;
                    if (prefix == null) continue;
                    harmony.Patch(method, prefix: new HarmonyMethod(typeof(ImagePatch), prefix));
                    count++;
                }
                else if (method.Name == "LoadTexture2D" && args.Length == 3 && args[1].ParameterType == typeof(string)
                         && args[2].ParameterType == typeof(Il2CppSystem.Action<Texture2D>))
                {
                    harmony.Patch(method, prefix: new HarmonyMethod(typeof(ImagePatch), nameof(LoadTexture2DUrlPrefix)));
                    count++;
                }
                else if (method.Name == "LoadTexture" && args.Length == 4 &&
                         args[0].ParameterType == typeof(GameObject) && args[1].ParameterType == typeof(string) &&
                         args[2].ParameterType == typeof(Il2CppSystem.Action))
                {
                    harmony.Patch(method, prefix: new HarmonyMethod(typeof(ImagePatch), nameof(LoadTextureUrlPrefix)));
                    count++;
                }
            }
            LilytransStore.Log?.Msg($"[LILY-IMG] URL image hooks registered: {count}.");
        }

        private static Texture2D UrlReplacement(string url)
        {
            if (Payloads.Count == 0 || !LilytransStore.Config.EnableImageTranslation || string.IsNullOrEmpty(url)) return null;
            try
            {
                if(Display.Guarded(url))return null;
                string key = UrlKey(url);
                var result = LoadTexture(key);
                if (result == null && Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                    !string.IsNullOrEmpty(uri.Query))
                {
                    // The game appends a build revision such as ?2606161000 to every public image.
                    // Prefer a revision-specific catalog entry when present, then fall back to the
                    // canonical path used by the authoring catalog.
                    result = LoadTexture("url:" + uri.GetLeftPart(UriPartial.Path));
                }
                if (result == null && url.IndexOf("/img/", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    UrlMisses.Count < 40 && UrlMisses.Add(key))
                    LilytransStore.Log?.Msg($"[LILY-IMG] URL miss: {LilytransStore.Sha256Hex(key)[..12]}");
                return result;
            }
            catch (Exception ex)
            {
                LilytransStore.Log?.Warning($"[LILY-IMG] URL replacement unavailable: {ex.Message}");
                return null;
            }
        }

        private static bool GetTextureUrlPrefix(string __0, Il2CppSystem.Action<Texture> __1)
        {
            if (__1 == null) return true;
            var replacement = UrlReplacement(__0);
            if (replacement == null) return true;
            try {__1.Invoke(replacement);} catch {LilytransStore.Log?.Warning("[LILY-IMG] completion callback failed");}
            return false;
        }

        private static bool GetTexture2DUrlPrefix(string __0, Il2CppSystem.Action<Texture2D> __1)
        {
            if (__1 == null) return true;
            var replacement = UrlReplacement(__0);
            if (replacement == null) return true;
            try {__1.Invoke(replacement);} catch {LilytransStore.Log?.Warning("[LILY-IMG] completion callback failed");}
            return false;
        }

        private static bool LoadTexture2DUrlPrefix(string __1, Il2CppSystem.Action<Texture2D> __2)
        {
            return GetTexture2DUrlPrefix(__1, __2);
        }

        private static bool LoadTextureUrlPrefix(GameObject __0, string __1, Il2CppSystem.Action __2)
        {
            if (__0 == null) return true;
            var replacement = UrlReplacement(__1);
            if (replacement == null) return true;
            try
            {
                bool applied = false;
                var raw = __0.GetComponent<RawImage>();
                if (raw != null)
                {
                    raw.texture = replacement;
                    applied = true;
                }

                var image = __0.GetComponent<Image>();
                if (image != null)
                {
                    var original = HitSource(image.sprite);
                    if(!shapeHook && original!=null)return true;
                    string spriteKey = replacement.GetInstanceID() + ":full:" + (original != null ? original.GetInstanceID() : 0);
                    if (!Sprites.TryGetValue(spriteKey, out var sprite) || sprite == null)
                    {
                        sprite = original != null ? CreateReplacementSprite(original, replacement) : Sprite.Create(
                            replacement,
                            new Rect(0, 0, replacement.width, replacement.height),
                            new Vector2(0.5f, 0.5f));
                        sprite.name = replacement.name;
                        Object.DontDestroyOnLoad(sprite);
                        Sprites[spriteKey] = sprite;
                    }
                    image.sprite = sprite;
                    applied = true;
                }

                var renderer = __0.GetComponent<SpriteRenderer>();
                if (renderer != null)
                {
                    var original = HitSource(renderer.sprite);
                    string spriteKey = replacement.GetInstanceID() + ":renderer:" + (original != null ? original.GetInstanceID() : 0);
                    if (!Sprites.TryGetValue(spriteKey, out var sprite) || sprite == null)
                    {
                        sprite = original != null ? CreateReplacementSprite(original, replacement) : Sprite.Create(
                            replacement,
                            new Rect(0, 0, replacement.width, replacement.height),
                            new Vector2(0.5f, 0.5f));
                        sprite.name = replacement.name;
                        Object.DontDestroyOnLoad(sprite);
                        Sprites[spriteKey] = sprite;
                    }
                    renderer.sprite = sprite;
                    applied = true;
                }

                if (!applied)
                {
                    LilytransStore.Log?.Warning($"[LILY-IMG] LoadTexture target has no supported renderer");
                    return true;
                }

                try { __2?.Invoke(); } catch { LilytransStore.Log?.Warning("[LILY-IMG] completion callback failed"); }
                return false;
            }
            catch (Exception ex)
            {
                LilytransStore.Log?.Warning($"[LILY-IMG] LoadTexture replacement failed: {ex.Message}");
                return true;
            }
        }

        // Some Rects in this build store 1024 as 1023.99994. Keep non-integral crops unchanged.
        private static int Pixel(float v) => Math.Abs(v - Math.Round(v)) < 0.001 ? (int)Math.Round(v) : (int)v;
        private static bool MatchesSuffix(Transform node, string suffix)
        {
            var parts=suffix.Split('/');
            for (int i=parts.Length-1; i>=0; i--,node=node.parent)
            {
                if (node==null) return false;
                var n=node.name;
                if (n==parts[i] || n==parts[i]+"(Clone)") continue;
                // Naninovel parks this panel under UI and reparents it to ModalUI
                // only while visible, without enabling the Image a second time.
                return i==0 && n=="UI" && suffix.StartsWith("ModalUI/BacklogUI/",StringComparison.Ordinal)
                    && node.parent!=null && node.parent.name=="Naninovel<Runtime>";
            }
            return true;
        }
        private static bool MatchesSource(ImageEntry e, Sprite s)
        {
            if (s==null || s.name!=e.Name || Pixel(s.rect.width)!=e.Width || Pixel(s.rect.height)!=e.Height) return false;
            // The blank, nine-sliced 160x52 controls share names with the printed artwork.
            if (e.GroupSize==1 && s.border.sqrMagnitude>0.001f) return false;
            return true;
        }

        // A prefab can be enabled before it is attached to the final canvas. Keep only
        // candidate images, never a snapshot of their old path or assigned sprite.
        private static readonly Dictionary<int,(Image image,int start,int attempt)> Waiting = new();
        private static readonly List<int> Due = new();
        private static readonly int[] Delays = { 1, 5, 20, 60 };
        private static readonly HashSet<string> RouteLog = new(StringComparer.Ordinal);
        private static void TraceRoute(Image image, Sprite source, string reason)
        {
            if (!LilytransStore.Config.EnableDebugLog || RouteLog.Count>=48) return;
            if (source.name!="button_clause" && !reason.StartsWith("applied ")) return;
            var parts=new List<string>();
            for(var node=image.transform;node!=null && parts.Count<6;node=node.parent)parts.Add(node.name);
            parts.Reverse();
            var text=$"{reason} {string.Join(" > ",parts)} {source.name} border={source.border.sqrMagnitude} frame={Time.frameCount}";
            if (RouteLog.Add(text)) LilytransStore.Log?.Msg("[LILY-ROUTE] "+text);
        }

        private static void Schedule(Image image, Sprite sprite, string reason)
        {
            if (image==null || sprite==null || Scoped.Count==0) return;
            var source=HitSource(sprite);
            if (source==null || !Scoped.TryGetValue(source.name,out var entries)) return;
            bool candidate=false;
            foreach (var e in entries)
                if (MatchesSource(e,source)) { candidate=true; break; }
            if (!candidate) return;
            var id=image.GetInstanceID();
            if (!Waiting.ContainsKey(id)) Waiting[id]=(image,Time.frameCount,0);
            TraceRoute(image,source,reason);
        }

        internal static void FlushScoped()
        {
            if (_applying || Waiting.Count==0) return;
            if (!LilytransStore.Config.EnableImageTranslation) {Waiting.Clear();return;}
            var frame=Time.frameCount;
            Due.Clear();
            foreach (var item in Waiting)
                if (frame-item.Value.start>=Delays[item.Value.attempt]) Due.Add(item.Key);
            foreach (var id in Due) {
                if (!Waiting.Remove(id,out var job) || job.image==null) continue;
                try {
                    _applying=true;
                    var img=job.image;
                    ApplyScoped(img,"deferred");
                    if (job.attempt+1<Delays.Length && img.sprite!=null && HitSource(img.sprite)==img.sprite
                        && Scoped.ContainsKey(img.sprite.name))
                        Waiting[id]=(img,job.start,job.attempt+1);
                } catch (Exception e) { LilytransStore.Log?.Warning("[LILY-ROUTE] Retry: "+e.GetType().Name); }
                finally { _applying=false; }
            }
        }

        // Only enable scoped art at the observed prefab path. Validate and load a whole letter
        // sequence before changing any slot. Keep the original object animation and raycast source.
        private static void ApplyScoped(Image image, string phase)
        {
            if (!shapeHook || Scoped.Count==0 || image.sprite==null) return;
            var source=HitSource(image.sprite);
            if (source==null || !Scoped.TryGetValue(source.name,out var candidates)) return;
            foreach (var entry in candidates)
            {
                if (!MatchesSource(entry,source) || !MatchesSuffix(image.transform,entry.PathSuffix)) continue;
                if (entry.GroupSize==1)
                {
                    var replacement=TranslateSprite(source,entry.Key);
                    if (replacement!=source) {
                        var ov=image.m_OverrideSprite;
                        if (replacement!=image.sprite) {
                            image.sprite=replacement;
                            TraceRoute(image,source,"applied "+phase);
                        }
                        // Keep an independent pressed/disabled sprite intact.
                        if (ov!=null && HitSource(ov)==source && ov!=replacement) image.overrideSprite=replacement;
                    }
                    return;
                }
                var owner=entry.PathSuffix[..entry.PathSuffix.LastIndexOf('/')];
                if (!Sequences.TryGetValue(owner,out var group) || group.Count!=entry.GroupSize) return;
                var parent=image.transform.parent;
                var pending=new List<(Image target,Sprite sprite)>(group.Count);
                foreach (var other in group)
                {
                    if (other.GroupSize!=group.Count) return;
                    var t=parent.Find(other.PathSuffix[(owner.Length+1)..]);
                    if (t==null) return;
                    var target=t.GetComponent<Image>();
                    if (target==null || target.sprite==null) return;
                    var orig=HitSource(target.sprite);
                    if (!MatchesSource(other,orig)) return;
                    var rep=TranslateSprite(orig,other.Key);
                    if (rep==orig) return;
                    pending.Add((target,rep));
                }
                foreach (var item in pending) {
                    var ov=item.target.m_OverrideSprite;
                    if (item.target.sprite!=item.sprite) item.target.sprite=item.sprite;
                    if (ov!=null && ov!=item.sprite && HitSource(ov)==HitSource(item.sprite))
                        item.target.overrideSprite=item.sprite;
                }
                return;
            }
        }

        private static Sprite TranslateSprite(Sprite original, string scopedKey=null)
        {
            if (original == null || !shapeHook) return original;
            var rect = original.rect;
            string sourceName = original.name ?? "";
            if (sourceName.StartsWith("LilyMod:", StringComparison.Ordinal)) sourceName = sourceName.Substring(8);
            string textureName = original.texture != null ? original.texture.name : "";
            string key = scopedKey ?? (textureName != null && textureName.StartsWith("LilyMod:url:", StringComparison.Ordinal)
                ? textureName.Substring(8) : $"sprite:{sourceName}:{Pixel(rect.width)}x{Pixel(rect.height)}");
            if(!Payloads.TryGetValue(key,out var asset))return original;
            string spriteKey = $"{key}:{asset.sha}:{HitSource(original).GetInstanceID()}";
            if (Sprites.TryGetValue(spriteKey, out var cached) && cached != null) return cached;
            var tex = LoadTexture(key);
            if (tex == null) return original;
            if (original.texture == tex) return original;
            var sprite = CreateReplacementSprite(original, tex);
            sprite.name = "LilyMod:" + sourceName;
            Object.DontDestroyOnLoad(sprite);
            Sprites[spriteKey] = sprite;
            return sprite;
        }

        internal static int PhysicsShapeCount(Sprite sprite)
        {
            return sprite != null ? sprite.GetPhysicsShapeCount() : 0;
        }

        internal static Sprite HitSource(Sprite sprite)
        {
            return sprite != null && HitSources.TryGetValue(sprite.GetInstanceID(), out var source) && source != null
                ? source : sprite;
        }

        private sealed class ShapeRaycastState
        {
            public Image Image;
            public Sprite Display;
        }

        private static void ButtonShapePrefix(Il2Cpp.ButtonShape __instance, out ShapeRaycastState __state)
        {
            __state = null;
            var image = __instance._image;
            if (image == null) image = __instance.GetComponent<Image>();
            if (image == null) return;
            var display = image.m_Sprite;
            var source = HitSource(display);
            if (source == display) return;
            __state = new ShapeRaycastState { Image = image, Display = display };
            // ButtonShape reads this backing field synchronously. No setter, renderer
            // invalidation or callback: only its original hit test sees the source sprite.
            image.m_Sprite = source;
        }

        private static void ButtonShapeFinalizer(ShapeRaycastState __state)
        {
            if (__state?.Image != null) __state.Image.m_Sprite = __state.Display;
        }

        // ButtonShape tests Sprite physics polygons, not its rendered mesh or alpha.
        // Sprite.Create defaults to no physics shape: losing these polygons makes
        // translated quest panels reject every touch. Retain the source for the game's
        // own polygon test; do not marshal Vector2 collections through stripped invokers.
        private static Sprite CreateReplacementSprite(Sprite original, Texture2D tex)
        {
            if (original.texture == tex) return original;
            var rect = original.rect;
            var pivot = original.pivot;
            var sprite = Sprite.Create(
                tex,
                new Rect(0, 0, tex.width, tex.height),
                new Vector2(pivot.x / rect.width, pivot.y / rect.height),
                original.pixelsPerUnit,
                0,
                SpriteMeshType.FullRect,
                original.border);
            HitSources[sprite.GetInstanceID()] = HitSource(original);
            return sprite;
        }

        private static Texture TranslateTexture(Texture original)
        {
            if (original == null) return original;
            string name = original.name ?? "";
            string key = name.StartsWith("LilyMod:", StringComparison.Ordinal)
                ? name.Substring(8) : $"texture:{name}:{original.width}x{original.height}";
            return LoadTexture(key) ?? original;
        }

        private static void SetSpritePrefix(Image __instance, ref Sprite value)
        {
            if (_applying || Payloads.Count == 0 || !LilytransStore.Config.EnableImageTranslation) return;
            try {
                if (value!=null && Scoped.ContainsKey(value.name)) Schedule(__instance,value,"setter");
                value = TranslateSprite(value);
            } catch { }
        }

        private static void ImageOnEnablePostfix(Image __instance)
        {
            if (_applying || Payloads.Count == 0 || !LilytransStore.Config.EnableImageTranslation || __instance == null) return;
            try
            {
                _applying = true;
                Schedule(__instance,__instance.sprite,"enable");
                ApplyScoped(__instance,"enable");
                Display.Observe(__instance);
                ApplyPhraseGroup(__instance);
                var orig = __instance.sprite;
                var rep = TranslateSprite(orig);
                if (rep != orig) __instance.sprite = rep;
                // Read backing m_OverrideSprite so we never create a spurious override when none existed.
                var ov = __instance.m_OverrideSprite;
                var repOv = TranslateSprite(ov);
                if (repOv != ov) __instance.overrideSprite = repOv;
            }
            catch { }
            finally { _applying = false; }
        }

        private static void ApplyPhraseGroup(Image source)
        {
            var parent = source.transform.parent;
            if (parent == null || !PhraseGroups.TryGetValue(parent.name, out var entry)) return;
            // Match the complete observed prefab letter set, never a single shared glyph.
            var letters = new List<Image>();
            foreach (string childName in entry.Children)
            {
                var child = parent.Find(childName);
                if (child == null) return;
                var letter = child.GetComponent<Image>();
                if (letter == null) return;
                letters.Add(letter);
            }
            var texture = LoadTexture(entry.Key);
            if (texture == null) return;
            string objectName = "LilyModPhrase:" + entry.Name;
            var existing = parent.Find(objectName);
            Image image;
            if (existing == null)
            {
                var go = new GameObject(objectName);
                var rt = go.AddComponent<RectTransform>();
                rt.SetParent(parent, false);
                rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.pivot = new Vector2(0f, 0f);
                rt.anchoredPosition = new Vector2(entry.Bounds[0], entry.Bounds[1]);
                rt.sizeDelta = new Vector2(entry.Bounds[2] - entry.Bounds[0], entry.Bounds[3] - entry.Bounds[1]);
                image = go.AddComponent<Image>();
                image.raycastTarget = false;
                image.preserveAspect = true;
            }
            else image = existing.GetComponent<Image>();
            if (image == null) return;
            if (image.sprite == null || image.sprite.texture != texture)
            {
                if (!Sprites.TryGetValue(entry.Key+entry.Sha256, out var sprite) || sprite == null)
                {
                    sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f));
                    sprite.name = "LilyMod:" + entry.Name;
                    Sprites[entry.Key+entry.Sha256] = sprite;
                }
                image.sprite = sprite;
            }
            // Leave letter GameObjects, animation components and event callbacks alive.
            // Only their original Japanese graphics are suppressed.
            foreach (var letter in letters) letter.enabled = false;
        }

        private static void SetTexturePrefix(RawImage __instance, ref Texture value)
        {
            if (_applying || Payloads.Count == 0 || !LilytransStore.Config.EnableImageTranslation || value == null) return;
            if (__instance != null && __instance.uvRect != new Rect(0f, 0f, 1f, 1f)) return;
            try { value = TranslateTexture(value); } catch { }
        }

        private static void MaskableGraphicOnEnablePostfix(MaskableGraphic __instance)
        {
            if (_applying || Payloads.Count == 0 || !LilytransStore.Config.EnableImageTranslation || __instance == null) return;
            try
            {
                var raw = __instance.TryCast<RawImage>();
                if (raw == null) return;
                ApplyRawImage(raw);
            }
            catch { }
        }

        private static void ApplyRawImage(RawImage raw)
        {
            if (_applying || Payloads.Count == 0 || !LilytransStore.Config.EnableImageTranslation || raw == null) return;
            if (raw.uvRect != new Rect(0f, 0f, 1f, 1f)) return;
            try
            {
                _applying = true;
                var orig = raw.texture;
                var rep = TranslateTexture(orig);
                if (rep != orig) raw.texture = rep;
            }
            catch { }
            finally { _applying = false; }
        }
    }
}
