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
    }

    public static class ImagePatch
    {
        private static readonly Dictionary<string, byte[]> Payloads = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, Texture2D> Textures = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, Sprite> Sprites = new(StringComparer.Ordinal);
        private static readonly Dictionary<int, Sprite> HitSources = new();
        private static readonly HashSet<int> OwnObjects = new();
        private static readonly HashSet<string> AppliedKeys = new(StringComparer.Ordinal);
        private static readonly HashSet<string> UrlMisses = new(StringComparer.Ordinal);
        private static string LoadedCatalogSha;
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

                harmony.Patch(AccessTools.Method(typeof(Il2Cpp.ButtonShape), "IsRaycastLocationValid"),
                    prefix: new HarmonyMethod(typeof(ImagePatch), nameof(ButtonShapePrefix)),
                    finalizer: new HarmonyMethod(typeof(ImagePatch), nameof(ButtonShapeFinalizer)));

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

                LilytransStore.Log?.Msg("[LILY-IMG] ImagePatch 20261202: sprite, URL and phrase hooks registered.");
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

        public static async Task<bool> PrepareFromCdnAsync(HttpClient client, string baseUrl, string localKoDir, string expectedCatalogSha, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(expectedCatalogSha))
                return false;

            string catalogPath = Path.Combine(localKoDir, "images.json");
            try
            {
                string json = File.Exists(catalogPath) ? File.ReadAllText(catalogPath, Encoding.UTF8) : null;
                if (json == null || !string.Equals(LilytransStore.Sha256FileHex(catalogPath), expectedCatalogSha, StringComparison.OrdinalIgnoreCase))
                {
                    using var req = new HttpRequestMessage(
                        HttpMethod.Get,
                        $"{baseUrl.TrimEnd('/')}/translations/ko/images.json?sha={Uri.EscapeDataString(expectedCatalogSha)}");
                    req.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
                    using var resp = await client.SendAsync(req, cancellationToken).ConfigureAwait(false);
                    resp.EnsureSuccessStatusCode();
                    byte[] raw = await resp.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                    if (!string.Equals(LilytransStore.Sha256BytesHex(raw), expectedCatalogSha, StringComparison.OrdinalIgnoreCase))
                    {
                        LilytransStore.Log?.Warning("[LILY-IMG] images.json SHA-256 mismatch, skipping.");
                        return false;
                    }
                    LilytransStore.AtomicWriteBytes(catalogPath, raw);
                    json = Encoding.UTF8.GetString(raw);
                }

                var entries = ParseCatalog(json);
                if (entries.Count == 0)
                {
                    // An explicitly empty catalog is valid; malformed/nonempty catalogs are not.
                    using var document = JsonDocument.Parse(json);
                    if (!document.RootElement.TryGetProperty("images", out var images)) return false;
                    return images.ValueKind == JsonValueKind.Array ? images.GetArrayLength() == 0 :
                        images.ValueKind == JsonValueKind.Object && !images.EnumerateObject().Any();
                }
                int failures = 0;

                await Parallel.ForEachAsync(
                    entries.GroupBy(e => e.File),
                    new ParallelOptions { MaxDegreeOfParallelism = 10, CancellationToken = cancellationToken },
                    async (group, ct) =>
                    {
                        var entry = group.First();
                        string dst = Path.Combine(localKoDir, entry.File.Replace('/', Path.DirectorySeparatorChar));
                        if (File.Exists(dst) && !string.IsNullOrEmpty(entry.Sha256) &&
                            string.Equals(LilytransStore.Sha256FileHex(dst), entry.Sha256, StringComparison.OrdinalIgnoreCase))
                        {
                            return;
                        }
                        using var req = new HttpRequestMessage(
                            HttpMethod.Get,
                            $"{baseUrl.TrimEnd('/')}/translations/ko/{entry.File}?sha={Uri.EscapeDataString(entry.Sha256 ?? "")}");
                        req.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
                        using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
                        resp.EnsureSuccessStatusCode();
                        byte[] bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(entry.Sha256) &&
                            !string.Equals(LilytransStore.Sha256BytesHex(bytes), entry.Sha256, StringComparison.OrdinalIgnoreCase))
                        {
                            LilytransStore.Log?.Warning($"[LILY-IMG] SHA-256 mismatch for {entry.File}, retry required.");
                            Interlocked.Increment(ref failures);
                            return;
                        }
                        LilytransStore.AtomicWriteBytes(dst, bytes);
                    }).ConfigureAwait(false);

                return failures == 0;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                LilytransStore.Log?.Warning($"[LILY-IMG] PrepareFromCdnAsync failed: {ex.Message}");
                return false;
            }
        }

        public static void LoadFromDisk(string koDir)
        {
            string catalogPath = Path.Combine(koDir, "images.json");
            if (!File.Exists(catalogPath)) return;
            try
            {
                string catalogSha = LilytransStore.Sha256FileHex(catalogPath);
                if (catalogSha == LoadedCatalogSha) return;
                Payloads.Clear();
                PhraseGroups.Clear();
                // Existing UI references stay valid until refreshed; new lookups use new pixels.
                Textures.Clear();
                Sprites.Clear();
                var entries = ParseCatalog(File.ReadAllText(catalogPath, Encoding.UTF8));
                bool complete = true;
                foreach (var entry in entries)
                {
                    string file = Path.Combine(koDir, entry.File.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(file)) { complete = false; continue; }
                    byte[] bytes = File.ReadAllBytes(file);
                    if (!string.IsNullOrEmpty(entry.Sha256) &&
                        !string.Equals(LilytransStore.Sha256BytesHex(bytes), entry.Sha256, StringComparison.OrdinalIgnoreCase))
                        { complete = false; continue; }
                    Payloads[entry.Key] = bytes;
                    if (entry.Kind == "phrase" && entry.Children?.Length > 0 && entry.Bounds?.Length == 4)
                        PhraseGroups[entry.Name] = entry;
                    if (!string.IsNullOrEmpty(entry.Url)) Payloads[UrlKey(entry.Url)] = bytes;
                }
                LoadedCatalogSha = complete ? catalogSha : null;
                if (Payloads.Count > 0)
                    LilytransStore.Log?.Msg($"[LILY-IMG] Ready: {Payloads.Count} verified replacement images.");
            }
            catch (Exception ex)
            {
                LilytransStore.Log?.Warning($"[LILY-IMG] LoadFromDisk failed: {ex.Message}");
            }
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

        private static Texture2D LoadTexture(string key)
        {
            if (Textures.TryGetValue(key, out var cached) && cached != null) return cached;
            if (!Payloads.TryGetValue(key, out var bytes)) return null;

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
            Textures[key] = tex;
            OwnObjects.Add(tex.GetInstanceID());
            if (AppliedKeys.Count < 30 && AppliedKeys.Add(key))
                LilytransStore.Log?.Msg($"[LILY-IMG] Applied {key}");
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
                    LilytransStore.Log?.Msg($"[LILY-IMG] URL miss: {url}");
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
            __1.Invoke(replacement);
            return false;
        }

        private static bool GetTexture2DUrlPrefix(string __0, Il2CppSystem.Action<Texture2D> __1)
        {
            if (__1 == null) return true;
            var replacement = UrlReplacement(__0);
            if (replacement == null) return true;
            __1.Invoke(replacement);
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
                    var original = image.sprite;
                    string spriteKey = replacement.name + ":full:" + (original != null ? original.GetInstanceID() : 0);
                    if (!Sprites.TryGetValue(spriteKey, out var sprite) || sprite == null)
                    {
                        sprite = original != null ? CreateReplacementSprite(original, replacement) : Sprite.Create(
                            replacement,
                            new Rect(0, 0, replacement.width, replacement.height),
                            new Vector2(0.5f, 0.5f));
                        sprite.name = replacement.name;
                        Object.DontDestroyOnLoad(sprite);
                        Sprites[spriteKey] = sprite;
                        OwnObjects.Add(sprite.GetInstanceID());
                    }
                    image.sprite = sprite;
                    applied = true;
                }

                var renderer = __0.GetComponent<SpriteRenderer>();
                if (renderer != null)
                {
                    var original = renderer.sprite;
                    string spriteKey = replacement.name + ":renderer:" + (original != null ? original.GetInstanceID() : 0);
                    if (!Sprites.TryGetValue(spriteKey, out var sprite) || sprite == null)
                    {
                        sprite = original != null ? CreateReplacementSprite(original, replacement) : Sprite.Create(
                            replacement,
                            new Rect(0, 0, replacement.width, replacement.height),
                            new Vector2(0.5f, 0.5f));
                        sprite.name = replacement.name;
                        Object.DontDestroyOnLoad(sprite);
                        Sprites[spriteKey] = sprite;
                        OwnObjects.Add(sprite.GetInstanceID());
                    }
                    renderer.sprite = sprite;
                    applied = true;
                }

                if (!applied)
                {
                    LilytransStore.Log?.Warning($"[LILY-IMG] LoadTexture target has no supported renderer: {__0.name} ({__1})");
                    return true;
                }

                __2?.Invoke();
                return false;
            }
            catch (Exception ex)
            {
                LilytransStore.Log?.Warning($"[LILY-IMG] LoadTexture replacement failed: {ex.Message}");
                return true;
            }
        }

        private static Sprite TranslateSprite(Sprite original)
        {
            if (original == null) return original;
            var rect = original.rect;
            string sourceName = original.name ?? "";
            if (sourceName.StartsWith("LilyMod:", StringComparison.Ordinal)) sourceName = sourceName.Substring(8);
            string textureName = original.texture != null ? original.texture.name : "";
            string key = textureName != null && textureName.StartsWith("LilyMod:url:", StringComparison.Ordinal)
                ? textureName.Substring(8) : $"sprite:{sourceName}:{(int)rect.width}x{(int)rect.height}";
            string spriteKey = $"{key}:{original.GetInstanceID()}";
            if (Sprites.TryGetValue(spriteKey, out var cached) && cached != null) return cached;
            var tex = LoadTexture(key);
            if (tex == null) return original;
            if (original.texture == tex) return original;
            var sprite = CreateReplacementSprite(original, tex);
            sprite.name = "LilyMod:" + sourceName;
            Object.DontDestroyOnLoad(sprite);
            Sprites[spriteKey] = sprite;
            OwnObjects.Add(sprite.GetInstanceID());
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

        private static void SetSpritePrefix(ref Sprite value)
        {
            if (_applying || Payloads.Count == 0 || !LilytransStore.Config.EnableImageTranslation) return;
            try { value = TranslateSprite(value); } catch { }
        }

        private static void ImageOnEnablePostfix(Image __instance)
        {
            if (_applying || Payloads.Count == 0 || !LilytransStore.Config.EnableImageTranslation || __instance == null) return;
            try
            {
                _applying = true;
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
                if (!Sprites.TryGetValue(entry.Key, out var sprite) || sprite == null)
                {
                    sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f));
                    sprite.name = "LilyMod:" + entry.Name;
                    Sprites[entry.Key] = sprite;
                    OwnObjects.Add(sprite.GetInstanceID());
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
