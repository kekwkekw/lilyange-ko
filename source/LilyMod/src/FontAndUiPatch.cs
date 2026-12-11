using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using Il2CppFebucci.UI;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;
using UnityEngine.UI;

namespace LilyMod
{
    public static class FontPatch
    {
        public static Font KoreanOsFont;
        public static TMP_FontAsset KoreanTmpFont;
        public static bool IsInitialized;

        private static int attempts;
        private static DateTime nextAttempt;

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
            if (!IsInitialized)
                EnsureKoreanFontInitialized();
            else
                AttachFallbackToSettings();
        }

        public static void ReloadFontFromDisk()
        {
            attempts=0;nextAttempt=DateTime.MinValue;
            IsInitialized = false;
            EnsureKoreanFontInitialized();
        }

        public static void EnsureKoreanFontInitialized()
        {
            if (IsInitialized || attempts>=8 || DateTime.UtcNow<nextAttempt)
                return;

            try
            {
                if (TMP_Settings.instance == null)
                    return;

                nextAttempt=DateTime.UtcNow.AddSeconds(Math.Min(30,1<<attempts++));
                KoreanOsFont = LoadKoreanOsFont();
                if (KoreanOsFont == null)
                {
                    LilytransStore.Log.Warning("[LILY-FONT] Failed to load any Korean OS/TTF font.");
                    return;
                }

                KoreanOsFont.hideFlags = HideFlags.HideAndDontSave;
                KoreanTmpFont = CreateKoreanTmpFont(KoreanOsFont);
                if (KoreanTmpFont == null)
                {
                    LilytransStore.Log.Warning("[LILY-FONT] Failed to create TMP_FontAsset.");
                    return;
                }

                KoreanTmpFont.name = "LilyMod_Korean_SDF";
                KoreanTmpFont.hideFlags = HideFlags.HideAndDontSave;

                AttachFallbackToSettings();
                EnableModernHangulLineBreaking();

                IsInitialized = true;
                LilytransStore.Log.Msg($"[LILY-FONT] Initialized Korean font fallback ({KoreanOsFont.name} -> {KoreanTmpFont.name}).");
            }
            catch (Exception ex)
            {
                LilytransStore.Log.Error($"[LILY-FONT] EnsureKoreanFontInitialized error: {ex}");
            }
        }

        private static Font LoadKoreanOsFont()
        {
            string path = LilytransStore.FontFilePath;
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                var font = TryCreateFontFromPath(path);
                if (font != null)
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
                if (osFont != null)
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
                            if (font != null)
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

        private static Font TryCreateFontFromPath(string path)
        {
            try
            {
                var f = new Font();
                Font.Internal_CreateFontFromPath(f, path);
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

        private static void AttachFallbackToSettings()
        {
            if (KoreanTmpFont == null || TMP_Settings.instance == null)
                return;

            try
            {
                var list = TMP_Settings.fallbackFontAssets;
                if (list == null)
                {
                    list = new Il2CppSystem.Collections.Generic.List<TMP_FontAsset>();
                    TMP_Settings.instance.m_fallbackFontAssets = list;
                }

                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] == KoreanTmpFont)
                        return;
                }

                list.Add(KoreanTmpFont);
            }
            catch (Exception ex)
            {
                LilytransStore.Log.Warning($"[LILY-FONT] AttachFallbackToSettings failed: {ex.Message}");
            }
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

        public static void EnsureLegacyFont(Text uiText)
        {
            if (KoreanOsFont == null || uiText == null)
                return;

            try
            {
                if (uiText.font == null || !uiText.font.HasCharacter('가'))
                    uiText.font = KoreanOsFont;
            }
            catch
            {
                // Ignore destroyed or unsupported UI.Text instances.
            }
        }
    }

    public static class UiTextPatch
    {
        private static readonly HashSet<string> LoggedHits = new HashSet<string>(StringComparer.Ordinal);
        private const int MaxLoggedHits = 20;

        public static void Apply(HarmonyLib.Harmony harmony)
        {
            try
            {
                var tmpSetText = AccessTools.PropertySetter(typeof(TMP_Text), "text");
                if (tmpSetText != null)
                {
                    harmony.Patch(tmpSetText, prefix: new HarmonyMethod(typeof(UiTextPatch), nameof(TmpSetTextPrefix)));
                    LilytransStore.Log.Msg("[LILY-UI] Hooked TMP_Text.set_text");
                }

                // Hook TMP_Text.SetText(string) and TMP_Text.SetText(string, bool) overloads
                int setTextHooked = 0;
                foreach (var m in typeof(TMP_Text).GetMethods(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (m.Name != "SetText") continue;
                    var ps = m.GetParameters();
                    if ((ps.Length == 1 && ps[0].ParameterType == typeof(string)) ||
                        (ps.Length == 2 && ps[0].ParameterType == typeof(string) && ps[1].ParameterType == typeof(bool)))
                    {
                        try
                        {
                            harmony.Patch(m, prefix: new HarmonyMethod(typeof(UiTextPatch), nameof(TmpSetTextMethodPrefix)));
                            setTextHooked++;
                        }
                        catch (Exception ex)
                        {
                            LilytransStore.Log.Warning($"[LILY-UI] Failed hooking TMP_Text.SetText({ps.Length}): {ex.Message}");
                        }
                    }
                }
                if (setTextHooked > 0)
                    LilytransStore.Log.Msg($"[LILY-UI] Hooked TMP_Text.SetText ({setTextHooked} overloads)");

                // Hook TextMeshProUGUI.OnEnable so static scene/prefab Japanese labels are translated on activation
                var tmpUguiOnEnable = AccessTools.Method(typeof(TextMeshProUGUI), "OnEnable");
                if (tmpUguiOnEnable != null)
                {
                    harmony.Patch(tmpUguiOnEnable, postfix: new HarmonyMethod(typeof(UiTextPatch), nameof(TmpOnEnablePostfix)));
                    LilytransStore.Log.Msg("[LILY-UI] Hooked TextMeshProUGUI.OnEnable");
                }

                var animatorSetText = AccessTools.Method(typeof(TextAnimator_TMP), "SetTextToSource", new[] { typeof(string) });
                if (animatorSetText != null)
                {
                    harmony.Patch(animatorSetText, prefix: new HarmonyMethod(typeof(UiTextPatch), nameof(TextAnimatorPrefix)));
                    LilytransStore.Log.Msg("[LILY-UI] Hooked TextAnimator_TMP.SetTextToSource");
                }

                var legacySetText = AccessTools.PropertySetter(typeof(Text), "text");
                if (legacySetText != null)
                {
                    harmony.Patch(legacySetText, prefix: new HarmonyMethod(typeof(UiTextPatch), nameof(LegacyTextPrefix)));
                    LilytransStore.Log.Msg("[LILY-UI] Hooked UnityEngine.UI.Text.set_text");
                }

                var legacyOnEnable = AccessTools.Method(typeof(Text), "OnEnable");
                if (legacyOnEnable != null)
                {
                    harmony.Patch(legacyOnEnable, postfix: new HarmonyMethod(typeof(UiTextPatch), nameof(LegacyOnEnablePostfix)));
                    LilytransStore.Log.Msg("[LILY-UI] Hooked UnityEngine.UI.Text.OnEnable");
                }
            }
            catch (Exception ex)
            {
                LilytransStore.Log.Error($"[LILY-UI] Apply failed: {ex.Message}");
            }
        }

        private static readonly Dictionary<int,(string jp,string ko)> Labels=new();
        private static void Remember(UnityEngine.Object label,string jp,string ko)
        {
            if(label==null || jp.Length>512)return;
            if(Labels.Count>=3000)Labels.Clear();
            Labels[label.GetInstanceID()]=(jp,ko);
        }
        internal static void RefreshLabels()
        {
            void Update(UnityEngine.Object label,string value,Action<string> put) {
                if(string.IsNullOrEmpty(value))return;
                string jp=Labels.TryGetValue(label.GetInstanceID(),out var pair) && value==pair.ko ? pair.jp:value;
                if(LilytransStore.TryTranslateUi(jp,out var ko) && ko!=value) {
                    Remember(label,jp,ko);put(ko);
                }
            }
            foreach(var t in UnityEngine.Object.FindObjectsOfType<TextMeshProUGUI>())
                if(t!=null && !IsDialoguePrinterComponent(t)) Update(t,t.text,x=>t.text=x);
            foreach(var t in UnityEngine.Object.FindObjectsOfType<Text>())
                if(t!=null)Update(t,t.text,x=>t.text=x);
        }

        private static bool IsAlreadyPureKorean(string s)
        {
            return LilytransStore.ContainsHangul(s) && !LilytransStore.ContainsJapanese(s);
        }

        private static bool IsDialoguePrinterComponent(TMP_Text instance)
        {
            if (instance == null) return false;
            string typeName = instance.GetIl2CppType()?.Name;
            return !string.IsNullOrEmpty(typeName) &&
                (typeName.Contains("Revealable") || typeName.Contains("Backlog"));
        }

        private static void TmpSetTextPrefix(TMP_Text __instance, ref string value)
        {
            try
            {
                if (string.IsNullOrEmpty(value) || !LilytransStore.Config.EnableUiTranslation)
                    return;
                if (IsAlreadyPureKorean(value))
                    return;
                if (IsDialoguePrinterComponent(__instance))
                    return;

                if (LilytransStore.TryTranslateUi(value, out var ko))
                {
                    Remember(__instance,value,ko);
                    LogHit("TMP", value, ko);
                    value = ko;
                }
            }
            catch
            {
                // Keep UI rendering safe.
            }
        }

        private static void TmpSetTextMethodPrefix(TMP_Text __instance, ref string __0)
        {
            try
            {
                if (string.IsNullOrEmpty(__0) || !LilytransStore.Config.EnableUiTranslation)
                    return;
                if (IsAlreadyPureKorean(__0))
                    return;
                if (IsDialoguePrinterComponent(__instance))
                    return;

                if (LilytransStore.TryTranslateUi(__0, out var ko))
                {
                    Remember(__instance,__0,ko);
                    LogHit("TMP.SetText", __0, ko);
                    __0 = ko;
                }
            }
            catch
            {
                // Keep UI rendering safe.
            }
        }

        private static void TmpOnEnablePostfix(TextMeshProUGUI __instance)
        {
            try
            {
                if (__instance == null || !LilytransStore.Config.EnableUiTranslation)
                    return;
                if (IsDialoguePrinterComponent(__instance))
                    return;

                string current = __instance.text;
                if (string.IsNullOrEmpty(current) || IsAlreadyPureKorean(current))
                    return;

                if (LilytransStore.TryTranslateUi(current, out var ko))
                {
                    Remember(__instance,current,ko);
                    LogHit("TMP.OnEnable", current, ko);
                    __instance.text = ko;
                }
            }
            catch
            {
                // Keep UI rendering safe.
            }
        }

        private static void LegacyOnEnablePostfix(Text __instance)
        {
            try
            {
                if (__instance == null || !LilytransStore.Config.EnableUiTranslation)
                    return;

                string current = __instance.text;
                if (string.IsNullOrEmpty(current))
                    return;

                if (!IsAlreadyPureKorean(current) && LilytransStore.TryTranslateUi(current, out var ko))
                {
                    Remember(__instance,current,ko);
                    LogHit("Legacy.OnEnable", current, ko);
                    __instance.text = ko;
                    current = ko;
                }

                if (LilytransStore.ContainsHangul(current))
                    FontPatch.EnsureLegacyFont(__instance);
            }
            catch
            {
                // Keep UI rendering safe.
            }
        }

        private static void TextAnimatorPrefix(ref string text)
        {
            try
            {
                if (string.IsNullOrEmpty(text) || !LilytransStore.Config.EnableUiTranslation)
                    return;
                if (IsAlreadyPureKorean(text))
                    return;

                if (LilytransStore.TryTranslateUi(text, out var ko))
                {
                    LogHit("Febucci", text, ko);
                    text = ko;
                }
            }
            catch
            {
                // Keep UI rendering safe.
            }
        }

        private static void LegacyTextPrefix(Text __instance, ref string value)
        {
            try
            {
                if (string.IsNullOrEmpty(value))
                    return;

                if (LilytransStore.Config.EnableUiTranslation &&
                    !IsAlreadyPureKorean(value) &&
                    LilytransStore.TryTranslateUi(value, out var ko))
                {
                    Remember(__instance,value,ko);
                    LogHit("LegacyUI", value, ko);
                    value = ko;
                }

                if (LilytransStore.ContainsHangul(value))
                    FontPatch.EnsureLegacyFont(__instance);
            }
            catch
            {
                // Keep UI rendering safe.
            }
        }

        private static void LogHit(string source, string original, string translated)
        {
            if(!LilytransStore.Config.EnableDebugLog)return;
            int limit = Math.Min(20,LilytransStore.Config.MaxDebugLogs);
            if (LoggedHits.Count >= limit || !LoggedHits.Add(original))
                return;

            LilytransStore.Log.Msg($"[LILY-UI] ({source}) \"{original}\" -> \"{translated}\"");
        }
    }
}
