using System;
using System.IO;
using System.Reflection;
using HarmonyLib;
using Il2CppTMPro;
using UnityEngine;
using Il2CppInterop.Runtime;
using UnityEngine.TextCore.LowLevel;

namespace LilyMod
{
    public static class FontPatch
    {
        public static Font KoreanOsFont;
        public static TMP_FontAsset KoreanTmpFont;
        public static bool IsInitialized;

        private static int attempts;
        private static bool loading;
        private static long nextAttempt=long.MinValue;

        public static void Apply(HarmonyLib.Harmony harmony)
        {
            try
            {
                var loadFont = AccessTools.Method(typeof(TMP_Text), "LoadFontAsset");
                if (loadFont != null)
                {
                    harmony.Patch(loadFont, postfix: new HarmonyMethod(typeof(FontPatch), nameof(EnsureFallbackPostfix)));
                    LilytransStore.Log.Msg("[LILY-FONT] Hooked TMP_Text.LoadFontAsset");
                }

                var revealableType = AccessTools.TypeByName("Il2CppNaninovel.UI.RevealableTMProText");
                var onEnable = revealableType != null ? AccessTools.Method(revealableType, "OnEnable") : null;
                if (onEnable != null)
                {
                    harmony.Patch(onEnable, postfix: new HarmonyMethod(typeof(FontPatch), nameof(EnsureFallbackPostfix)));
                    LilytransStore.Log.Msg("[LILY-FONT] Hooked RevealableTMProText.OnEnable");
                }
            }
            catch (Exception ex)
            {
                LilytransStore.Log.Error($"[LILY-FONT] Apply failed: {ex.Message}");
            }
        }

        private static void EnsureFallbackPostfix()
        {
            if (!IsInitialized || KoreanOsFont==null || KoreanTmpFont==null)
                EnsureKoreanFontInitialized();
            else
                AttachFallbackToSettings();
        }

        public static void ReloadFontFromDisk()
        {
            attempts=0;nextAttempt=long.MinValue;
            IsInitialized = false;
            EnsureKoreanFontInitialized();
        }

        public static void EnsureKoreanFontInitialized()
        {
            if (loading) return;
            if (IsInitialized) {
                if (KoreanOsFont!=null && KoreanTmpFont!=null) return;
                IsInitialized=false;
                attempts=0;
                nextAttempt=long.MinValue;
                LilytransStore.PendingUiReload=true;
            }
            long now=Environment.TickCount64;
            if (now<nextAttempt)return;

            try
            {
                loading=true;
                if (TMP_Settings.instance == null)
                    return;

                nextAttempt=now+1000L*Math.Min(30,1<<attempts);
                attempts=Math.Min(5,attempts+1);
                var font = LoadKoreanOsFont();
                if (font == null || !font.HasCharacter('가')) return;
                var next = CreateKoreanTmpFont(font);
                if (next==null) {
                    if(KoreanOsFont==null) {
                        font.hideFlags=HideFlags.HideAndDontSave;
                        KoreanOsFont=font;
                        LilytransStore.PendingUiReload=true;
                    }
                    return;
                }
                next.name = "LilyMod_Korean_SDF";
                var previous = KoreanTmpFont;
                if (!Attach(next,previous)) return;
                font.hideFlags = HideFlags.HideAndDontSave;
                next.hideFlags = HideFlags.HideAndDontSave;
                if (KoreanOsFont!=null && KoreanOsFont!=font) KoreanOsFont.hideFlags=HideFlags.None;
                KoreanOsFont = font;
                KoreanTmpFont = next;
                LilytransStore.PendingUiReload=true;
                EnableModernHangulLineBreaking();

                IsInitialized = true;
                LilytransStore.Log.Msg($"[LILY-FONT] Initialized Korean font fallback ({KoreanOsFont.name} -> {KoreanTmpFont.name}).");
            }
            catch (Exception ex)
            {
                RuntimeModules.Fault("tmp-init",ex);
                LilytransStore.Log.Error($"[LILY-FONT] EnsureKoreanFontInitialized error: {ex.GetType().Name}");
            }
            finally { loading=false; }
        }

        private static Font LoadKoreanOsFont()
        {
            string path = LilytransStore.FontFilePath;
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                var font = TryCreateFontFromPath(path);
                if (font != null && font.HasCharacter('가'))
                {
                    LilytransStore.Log.Msg($"[LILY-FONT] Loaded bundled font: {path}");
                    return font;
                }
            }

            try
            {
                string[] candidates =
                {
                    "Noto Sans CJK KR",
                    "NotoSansCJK-Regular",
                    "SamsungKorean",
                    "Droid Sans Fallback",
                    "Roboto"
                };
                var osFont = Font.CreateDynamicFontFromOSFont(candidates, 32);
                if (osFont != null && osFont.HasCharacter('가'))
                {
                    LilytransStore.Log.Msg($"[LILY-FONT] Loaded OS font via CreateDynamicFontFromOSFont: {osFont.name}");
                    return osFont;
                }
            }
            catch (Exception ex)
            {
                LilytransStore.Log.Warning($"[LILY-FONT] CreateDynamicFontFromOSFont failed: {ex.Message}");
            }

            try
            {
                var paths = Font.GetPathsToOSFonts();
                if (paths != null)
                {
                    foreach (var osPath in paths)
                    {
                        if (string.IsNullOrEmpty(osPath)) continue;
                        if (osPath.IndexOf("KR", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            osPath.IndexOf("Korean", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            osPath.IndexOf("CJK", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            var font = TryCreateFontFromPath(osPath);
                            if (font != null && font.HasCharacter('가'))
                            {
                                LilytransStore.Log.Msg($"[LILY-FONT] Loaded OS font from path: {osPath}");
                                return font;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LilytransStore.Log.Warning($"[LILY-FONT] GetPathsToOSFonts scan failed: {ex.Message}");
            }

            return null;
        }

        private static AssetBundle _fontBundle;
        internal static Font TryBundledFace(string filename)
        {
            try {
                if(_fontBundle==null) {
                    var file=FontPack.Resolve(LilytransStore.RootDir);
                    // This player strips the synchronous LoadFromFile internal call.
                    // Use the same entry point as Addressables. Unity completes a
                    // file request when the assetBundle property is accessed.
                    try { _fontBundle=AssetBundle.LoadFromFileAsync(file).assetBundle; }
                    catch(Exception e) { LilytransStore.Log?.Warning("[LILY-FONT] File request: "+e.Message); }
                    if(_fontBundle==null) {
                        var bytes=new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<byte>(File.ReadAllBytes(file));
                        _fontBundle=AssetBundle.LoadFromMemory(bytes);
                    }
                    if(_fontBundle==null)throw new InvalidDataException("Cannot open font pack");
                }
                if(_fontBundle==null)return null;
                var asset=_fontBundle.LoadAsset("assets/fonts/"+filename.ToLowerInvariant(),Il2CppType.Of<Font>());
                var font=asset?.TryCast<Font>();
                if(font==null || !font.HasCharacter('가') || !font.HasCharacter('힣'))
                    throw new InvalidDataException("No Korean glyphs in "+filename);
                FontPack.AfterLoad(LilytransStore.RootDir);
                LilytransStore.Log?.Msg("[LILY-FONT] Loaded pack font "+font.name);
                return font;
            }catch(Exception e){
                RuntimeModules.Fault("font-pack",e);
                LilytransStore.Log?.Warning("[LILY-FONT] Pack: "+e.Message);
                return null;
            }
        }

        internal static Font TryCreateFontFromPath(string path)
        {
            try
            {
                string name=Path.GetFileName(path);
                if(name is "ResourceHanRoundedKR-Medium.ttf" or "ResourceHanRoundedKR-Bold.ttf" or "NotoSansKR-Regular.ttf") {
                    var asset=TryBundledFace(name);
                    if(asset!=null)return asset;
                }
                // The path constructor creates one native font. Reinitialising a
                // default Font on Android can leave the original native face.
                var f = new Font(path);
                LilytransStore.Log.Msg($"[LILY-FONT] File {Path.GetFileName(path)} name={f.name} ko={f.HasCharacter('가')} last={f.HasCharacter('힣')}");
                return f;
            }
            catch (Exception ex)
            {
                LilytransStore.Log.Warning($"[LILY-FONT] Internal_CreateFontFromPath({path}) failed: {ex.Message}");
                return null;
            }
        }

        private static TMP_FontAsset CreateKoreanTmpFont(Font osFont)
        {
            try
            {
                var tmp = TMP_FontAsset.CreateFontAsset(
                    osFont,
                    90,
                    9,
                    GlyphRenderMode.SDFAA,
                    1024,
                    1024,
                    AtlasPopulationMode.Dynamic,
                    true);
                if (tmp != null)
                    return tmp;
            }
            catch (Exception ex)
            {
                LilytransStore.Log.Warning($"[LILY-FONT] 8-arg CreateFontAsset failed, falling back: {ex.Message}");
            }

            try
            {
                return TMP_FontAsset.CreateFontAsset(osFont);
            }
            catch (Exception ex)
            {
                LilytransStore.Log.Error($"[LILY-FONT] 1-arg CreateFontAsset failed: {ex.Message}");
                return null;
            }
        }

        private static void AttachFallbackToSettings() => Attach(KoreanTmpFont,null);

        private static bool Attach(TMP_FontAsset next,TMP_FontAsset previous)
        {
            try {
                if (next==null || TMP_Settings.instance==null) return false;
                var list=TMP_Settings.fallbackFontAssets;
                if (list==null) {
                    list=new Il2CppSystem.Collections.Generic.List<TMP_FontAsset>();
                    TMP_Settings.instance.m_fallbackFontAssets=list;
                }
                for (int i=0;i<list.Count;i++) {
                    var slot=list[i];
                    if (slot==next) return true;
                    if (!ReferenceEquals(previous,null) && !ReferenceEquals(slot,null) &&
                        (slot.Pointer==previous.Pointer || previous!=null && slot==previous)) {
                        list[i]=next;
                        if(previous!=null)previous.hideFlags=HideFlags.None;
                        return true;
                    }
                }
                list.Add(next);
                return true;
            } catch(Exception e) { RuntimeModules.Fault("tmp",e); return false; }
        }

        internal static void Detach()
        {
            try {
                if (_fontBundle!=null) { _fontBundle.Unload(false); _fontBundle=null; }
                if (KoreanTmpFont!=null && TMP_Settings.instance!=null)
                    TMP_Settings.fallbackFontAssets?.Remove(KoreanTmpFont);
            } catch(Exception e) { RuntimeModules.Fault("tmp",e); }
        }

        private static void EnableModernHangulLineBreaking()
        {
            try
            {
                var prop = typeof(TMP_Settings).GetProperty(
                    "useModernHangulLineBreakingRules",
                    BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance);
                if (prop != null && prop.CanWrite)
                {
                    prop.SetValue(prop.GetSetMethod().IsStatic ? null : TMP_Settings.instance, true);
                }
            }
            catch (Exception ex)
            {
                LilytransStore.Log.Warning($"[LILY-FONT] useModernHangulLineBreakingRules failed: {ex.Message}");
            }
        }

    }
}
