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
        public int Width;
        public int Height;
        public string File;   // relative to translations/ko/, e.g. "images/logo.png"
        public string Sha256;
        public int Bytes;
    }

    public static class ImagePatch
    {
        private static readonly Dictionary<string, byte[]> Payloads = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, Texture2D> Textures = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, Sprite> Sprites = new(StringComparer.Ordinal);
        private static readonly HashSet<int> OwnObjects = new();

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

                LilytransStore.Log?.Msg("[LILY-IMG] ImagePatch hooks registered.");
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
                    int w = el.TryGetProperty("width", out var wd) && wd.ValueKind == JsonValueKind.Number ? wd.GetInt32() : 0;
                    int h = el.TryGetProperty("height", out var ht) && ht.ValueKind == JsonValueKind.Number ? ht.GetInt32() : 0;
                    string file = el.TryGetProperty("file", out var fl) && fl.ValueKind == JsonValueKind.String ? fl.GetString() : "";
                    string sha = el.TryGetProperty("sha256", out var sh) && sh.ValueKind == JsonValueKind.String ? sh.GetString() : "";
                    int bytes = el.TryGetProperty("bytes", out var bt) && bt.ValueKind == JsonValueKind.Number ? bt.GetInt32() : 0;
                    if (string.IsNullOrEmpty(file)) return;
                    string key = !string.IsNullOrEmpty(keyHint) && keyHint.Contains(':')
                        ? keyHint
                        : $"{kind}:{name}:{w}x{h}";
                    entries.Add(new ImageEntry
                    {
                        Key = key,
                        Kind = kind,
                        Name = name,
                        Width = w,
                        Height = h,
                        File = file.Replace('\\', '/').TrimStart('/'),
                        Sha256 = sha?.ToLowerInvariant() ?? "",
                        Bytes = bytes,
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

        public static async Task<bool> PrepareFromCdnAsync(HttpClient client, string baseUrl, string localKoDir, string expectedCatalogSha)
        {
            if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(expectedCatalogSha))
                return false;

            string catalogPath = Path.Combine(localKoDir, "images.json");
            try
            {
                string json = File.Exists(catalogPath) ? File.ReadAllText(catalogPath, Encoding.UTF8) : null;
                if (json == null || !string.Equals(LilytransStore.Sha256FileHex(catalogPath), expectedCatalogSha, StringComparison.OrdinalIgnoreCase))
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl.TrimEnd('/')}/translations/ko/images.json");
                    req.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
                    using var resp = await client.SendAsync(req).ConfigureAwait(false);
                    resp.EnsureSuccessStatusCode();
                    byte[] raw = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    if (!string.Equals(LilytransStore.Sha256BytesHex(raw), expectedCatalogSha, StringComparison.OrdinalIgnoreCase))
                    {
                        LilytransStore.Log?.Warning("[LILY-IMG] images.json SHA-256 mismatch, skipping.");
                        return false;
                    }
                    LilytransStore.AtomicWriteBytes(catalogPath, raw);
                    json = Encoding.UTF8.GetString(raw);
                }

                var entries = ParseCatalog(json);
                if (entries.Count == 0) return false;

                await Parallel.ForEachAsync(
                    entries.GroupBy(e => e.File),
                    new ParallelOptions { MaxDegreeOfParallelism = 10 },
                    async (group, ct) =>
                    {
                        var entry = group.First();
                        string dst = Path.Combine(localKoDir, entry.File.Replace('/', Path.DirectorySeparatorChar));
                        if (File.Exists(dst) && !string.IsNullOrEmpty(entry.Sha256) &&
                            string.Equals(LilytransStore.Sha256FileHex(dst), entry.Sha256, StringComparison.OrdinalIgnoreCase))
                        {
                            return;
                        }
                        using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl.TrimEnd('/')}/translations/ko/{entry.File}");
                        req.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
                        using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
                        resp.EnsureSuccessStatusCode();
                        byte[] bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(entry.Sha256) &&
                            !string.Equals(LilytransStore.Sha256BytesHex(bytes), entry.Sha256, StringComparison.OrdinalIgnoreCase))
                        {
                            LilytransStore.Log?.Warning($"[LILY-IMG] SHA-256 mismatch for {entry.File}, skipping.");
                            return;
                        }
                        LilytransStore.AtomicWriteBytes(dst, bytes);
                    }).ConfigureAwait(false);

                return true;
            }
            catch (Exception ex)
            {
                LilytransStore.Log?.Warning($"[LILY-IMG] PrepareFromCdnAsync failed: {ex.Message}");
                return false;
            }
        }

        public static void LoadFromDisk(string koDir)
        {
            Payloads.Clear();
            string catalogPath = Path.Combine(koDir, "images.json");
            if (!File.Exists(catalogPath)) return;
            try
            {
                var entries = ParseCatalog(File.ReadAllText(catalogPath, Encoding.UTF8));
                foreach (var entry in entries)
                {
                    string file = Path.Combine(koDir, entry.File.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(file)) continue;
                    byte[] bytes = File.ReadAllBytes(file);
                    if (!string.IsNullOrEmpty(entry.Sha256) &&
                        !string.Equals(LilytransStore.Sha256BytesHex(bytes), entry.Sha256, StringComparison.OrdinalIgnoreCase))
                        continue;
                    Payloads[entry.Key] = bytes;
                }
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
            return tex;
        }

        private static Sprite TranslateSprite(Sprite original)
        {
            if (original == null || OwnObjects.Contains(original.GetInstanceID())) return original;
            var rect = original.rect;
            string key = $"sprite:{original.name}:{(int)rect.width}x{(int)rect.height}";
            string spriteKey = $"{key}:{original.GetInstanceID()}";
            if (Sprites.TryGetValue(spriteKey, out var cached) && cached != null) return cached;
            var tex = LoadTexture(key);
            if (tex == null) return original;
            var pivot = original.pivot;
            var sprite = Sprite.Create(
                tex,
                new Rect(0, 0, tex.width, tex.height),
                new Vector2(pivot.x / rect.width, pivot.y / rect.height),
                original.pixelsPerUnit,
                0,
                SpriteMeshType.FullRect,
                original.border);
            sprite.name = "LilyMod:" + original.name;
            Object.DontDestroyOnLoad(sprite);
            Sprites[spriteKey] = sprite;
            OwnObjects.Add(sprite.GetInstanceID());
            return sprite;
        }

        private static Texture TranslateTexture(Texture original)
        {
            if (original == null || OwnObjects.Contains(original.GetInstanceID())) return original;
            string key = $"texture:{original.name}:{original.width}x{original.height}";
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
