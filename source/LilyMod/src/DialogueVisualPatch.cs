using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Il2CppNaninovel;
using Il2CppNaninovel.UI;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace LilyMod
{
    /// <summary>
    /// Dialogue window opacity control & transparent text readability enhancement
    /// modeled after GCMod's VisualPatch + TextStylePatch + DialogueMaterialStyle,
    /// adapted to Lilianze's Naninovel CustomDialogue / Dialogue / TMProDialogue prefabs.
    /// Supports BOTH Legacy RevealableUIText/Text (with CircleOutline/Outline/Shadow)
    /// AND TMP RevealableTMProText/TextMeshProUGUI (with per-component material SDF outline).
    /// Integrates seamlessly with Lilianze's native GameSettingsWindowAlphaSlider & PreviewPrinter.
    /// </summary>
    public static class DialogueVisualPatch
    {
        private sealed class LegacyTextState
        {
            public Text Text;
            public bool IsName;
            public bool Applied;
            public Color OriginalRgb;
            public Color LastStyledRgb;

            // Optional CircleOutline / Shadow / Outline original state
            public Il2Cpp.CircleOutline CircleOutline;
            public bool CircleOutlineCaptured;
            public bool CircleOutlineWasEnabled;
            public Color CircleOutlineOriginalColor;
            public float CircleOutlineOriginalDist;

            public Outline AddedOutline;
            public Shadow ExistingShadow;
            public bool ShadowCaptured;
            public bool ShadowWasEnabled;
            public Color ShadowOriginalColor;
            public Vector2 ShadowOriginalDist;
        }

        private sealed class TmpTextState
        {
            public TextMeshProUGUI Text;
            public bool IsName;
            public bool Applied;
            public Color OriginalRgb;
            public Color LastStyledRgb;
            public Material Material;
            public bool HasOrigFaceDilate;
            public float OrigFaceDilate;
            public bool HasOrigOutlineWidth;
            public float OrigOutlineWidth;
            public bool HasOrigOutlineSoftness;
            public float OrigOutlineSoftness;
            public bool HasOrigOutlineColor;
            public Color OrigOutlineColor;
            public bool HasOrigOutlineKeyword;
            public bool OrigOutlineKeyword;
        }

        private sealed class PrinterVisualState
        {
            public Component Owner;
            public Image TextPanelBg;
            public Image AuthorNamePanelBg;
            public float OrigTextPanelAlpha = 1f;
            public float OrigAuthorPanelAlpha = 1f;
            // Captured after the native setter. Never substitute an overridden
            // Image.color for the game's own opacity when the user selects Default.
            public float NativeWindowAlpha = -1f;
            public bool WaitingForStart;
            public readonly List<LegacyTextState> LegacyTexts = new();
            public readonly List<TmpTextState> TmpTexts = new();
        }

        private static readonly Dictionary<int, PrinterVisualState> Printers = new();
        private static float _nativeSliderAlpha = -1f;

        private static Color _messageColor = Color.white;
        private static Color _nameColor = Color.white;
        private static Color _outlineColor = new Color(0.14f, 0.14f, 0.14f, 0.92f);

        public static void Apply(HarmonyLib.Harmony harmony)
        {
            RefreshParsedColors();
            try
            {
                PatchMethod(harmony, typeof(RevealableTextPrinterPanel), "Start", null, nameof(PrinterStartedPostfix));
                PatchMethod(harmony, typeof(RevealableTextPrinterPanel), "OnEnable", null, nameof(PrinterChangedPostfix));
                PatchMethod(harmony, typeof(RevealableTextPrinterPanel), "OnAuthorChanged", null, nameof(PrinterChangedPostfix));
                PatchMethod(harmony, typeof(RevealableTextPrinterPanel), "SetWindowAlpha", Type.EmptyTypes, nameof(WindowAlphaPostfix));
                PatchMethod(harmony, typeof(RevealableTextPrinterPanel), "HandleVisibilityChanged", new[] { typeof(bool) }, nameof(PrinterChangedPostfix));
                PatchMethod(harmony, typeof(RevealableTextPrinterPanel), "SetActiveAppearance", null, nameof(PrinterChangedPostfix));
                PatchMethod(harmony, typeof(RevealableTextPrinterPanel), "SetAuthorNameText", new[] { typeof(string) }, nameof(PrinterChangedPostfix));

                PatchMethod(harmony, typeof(GameSettingsWindowAlphaSlider), "Start", null, nameof(AlphaSliderStartPostfix));
                PatchMethod(harmony, typeof(GameSettingsWindowAlphaSlider), "OnValueChanged", new[] { typeof(float) }, nameof(AlphaSliderChangedPostfix));

                PatchMethod(harmony, typeof(GameSettingsPreviewPrinter), "Show", null, nameof(PreviewPrinterPostfix));
                PatchMethod(harmony, typeof(GameSettingsPreviewPrinter), "StartPrinting", null, nameof(PreviewPrinterPostfix));

                LilyModCore.Log?.Msg("[LILY-VIS] DialogueVisualPatch hooks registered.");
            }
            catch (Exception ex)
            {
                LilyModCore.Log?.Warning($"[LILY-VIS] Apply failed: {ex.Message}");
            }
        }

        private static void PatchMethod(HarmonyLib.Harmony harmony, Type type, string methodName, Type[] paramTypes, string postfixName)
        {
            try
            {
                var method = paramTypes != null
                    ? AccessTools.Method(type, methodName, paramTypes)
                    : AccessTools.Method(type, methodName);
                if (method == null) throw new MissingMethodException(type.Name,methodName);
                harmony.Patch(method, postfix: new HarmonyMethod(typeof(DialogueVisualPatch), postfixName));
            }
            catch (Exception ex)
            {
                RuntimeModules.Miss(methodName,ex);
                LilyModCore.Log?.Warning($"[LILY-VIS] Hook {type.Name}.{methodName} failed: {ex.Message}");
            }
        }

        public static void RefreshParsedColors()
        {
            var cfg = LilytransStore.Config;
            _messageColor = ParseHex(cfg.MessageTextColorHex, Color.white);
            _nameColor = ParseHex(cfg.NameTextColorHex, Color.white);
            _outlineColor = ParseHex(cfg.OutlineColorHex, new Color(0.14f, 0.14f, 0.14f, 0.92f));
        }

        private static Color ParseHex(string hex, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(hex)) return fallback;
            string s = hex.Trim().TrimStart('#');
            if (ColorUtility.TryParseHtmlString("#" + s, out var parsed))
                return parsed;
            return fallback;
        }

        // OnEnable can run before Naninovel records its default text colors.
        // Styling that early makes the printer remember our white face as its original.
        private static void PrinterStartedPostfix(RevealableTextPrinterPanel __instance)
        {
            if (__instance == null) return;
            try
            {
                var state = Track(__instance);
                state.WaitingForStart = false;
                ApplyToPrinter(state);
            }
            catch (Exception ex) { RuntimeModules.Fault("dialogue-start", ex); }
        }

        // The game may set alpha again after the settings panel closes and on
        // subsequent lines. Correct only the background on the hot path.
        private static void WindowAlphaPostfix(RevealableTextPrinterPanel __instance)
        {
            if (__instance == null) return;
            try
            {
                var state = Track(__instance);
                if (state.TextPanelBg == null) return;
                var native = Clamp01(__instance.windowColor.a);
                bool changed = Math.Abs(native - state.NativeWindowAlpha) > 0.0001f;
                state.NativeWindowAlpha = native;
                if (state.WaitingForStart) return;
                float alpha = LilytransStore.Config.DialogueWindowAlpha;
                if (alpha >= 0f)
                {
                    var style = DialogueStyle.Resolve(LilytransStore.Config, native, state.OrigAuthorPanelAlpha);
                    SetImageAlpha(state.TextPanelBg, style.Window);
                    SetImageAlpha(state.AuthorNamePanelBg, style.Name);
                }
                else if (changed) ApplyToPrinter(state);
            }
            catch (Exception ex) { RuntimeModules.Fault("dialogue-alpha", ex); }
        }

        private static void PrinterChangedPostfix(RevealableTextPrinterPanel __instance)
        {
            if (__instance == null) return;
            try { ApplyToPrinter(Track(__instance)); } catch (Exception ex) { RuntimeModules.Fault("dialogue-style", ex); }
        }

        private static void PreviewPrinterPostfix(GameSettingsPreviewPrinter __instance)
        {
            if (__instance == null) return;
            try { ApplyToPrinter(Track(__instance)); } catch (Exception ex) { RuntimeModules.Fault("dialogue-style", ex); }
        }

        private static void AlphaSliderStartPostfix(GameSettingsWindowAlphaSlider __instance)
        {
            if (__instance == null) return;
            try
            {
                var slider = __instance.GetComponent<Slider>();
                if (slider != null)
                {
                    _nativeSliderAlpha = Clamp01(slider.value);
                    ApplyAllTracked();
                }
            }
            catch { }
        }

        private static void AlphaSliderChangedPostfix(float value)
        {
            try
            {
                _nativeSliderAlpha = Clamp01(value);
                ApplyAllTracked();
            }
            catch { }
        }

        public static void ApplyAllTracked()
        {
            RefreshParsedColors();
            var expired = new List<int>();
            foreach (var kv in Printers)
            {
                if (kv.Value.Owner == null)
                {
                    expired.Add(kv.Key);
                    continue;
                }
                try { ApplyToPrinter(kv.Value); } catch (Exception ex) { RuntimeModules.Fault("dialogue-refresh", ex); }
            }
            foreach (int id in expired) Printers.Remove(id);
        }

        internal static void Prune()
        {
            foreach (var kv in Printers.ToArray())
                if (kv.Value.Owner == null) Printers.Remove(kv.Key);
        }

        private static PrinterVisualState Track(Component owner)
        {
            int id = owner.GetInstanceID();
            if (!Printers.TryGetValue(id, out var state) || state.Owner == null)
            {
                state = DiscoverPrinterVisuals(owner);
                Printers[id] = state;
            }
            return state;
        }

        private static PrinterVisualState DiscoverPrinterVisuals(Component owner)
        {
            var state = new PrinterVisualState { Owner = owner };
            var root = owner.transform;

            foreach (var img in root.GetComponentsInChildren<Image>(true))
            {
                if (img == null) continue;
                string name = img.gameObject.name;
                if (state.TextPanelBg == null && string.Equals(name, "TextPanel", StringComparison.Ordinal))
                    state.TextPanelBg = img;
                else if (state.AuthorNamePanelBg == null &&
                         (string.Equals(name, "AuthorNamePanel", StringComparison.Ordinal) ||
                          string.Equals(name, "ActorNamePanel", StringComparison.Ordinal)))
                    state.AuthorNamePanelBg = img;
            }

            if (state.TextPanelBg != null) state.OrigTextPanelAlpha = state.TextPanelBg.color.a;
            if (state.AuthorNamePanelBg != null) state.OrigAuthorPanelAlpha = state.AuthorNamePanelBg.color.a;
            state.WaitingForStart = owner is RevealableTextPrinterPanel;

            foreach (var t in root.GetComponentsInChildren<Text>(true))
            {
                if (t == null) continue;
                string gname = t.gameObject.name;
                bool isDialogue = string.Equals(gname, "DialogueText", StringComparison.Ordinal);
                bool isAuthor = string.Equals(gname, "AuthorNameText", StringComparison.Ordinal)
                             || string.Equals(gname, "ActorNameText", StringComparison.Ordinal);
                if (!isDialogue && !isAuthor) continue;

                var lts = new LegacyTextState { Text = t, IsName = isAuthor };
                CaptureLegacyEffects(lts);
                state.LegacyTexts.Add(lts);
            }

            foreach (var tmp in root.GetComponentsInChildren<TextMeshProUGUI>(true))
            {
                if (tmp == null) continue;
                string gname = tmp.gameObject.name;
                bool isDialogue = string.Equals(gname, "DialogueText", StringComparison.Ordinal);
                bool isAuthor = string.Equals(gname, "AuthorNameText", StringComparison.Ordinal)
                             || string.Equals(gname, "ActorNameText", StringComparison.Ordinal);
                if (!isDialogue && !isAuthor) continue;

                state.TmpTexts.Add(new TmpTextState { Text = tmp, IsName = isAuthor });
            }

            return state;
        }

        private static void CaptureLegacyEffects(LegacyTextState lts)
        {
            var go = lts.Text.gameObject;
            lts.CircleOutline=go.GetComponent<Il2Cpp.CircleOutline>();
            lts.ExistingShadow = go.GetComponent<Shadow>();
        }

        private static void ApplyToPrinter(PrinterVisualState state)
        {
            if (state.WaitingForStart) return;
            var cfg = LilytransStore.Config;
            float native = state.NativeWindowAlpha >= 0 ? state.NativeWindowAlpha :
                _nativeSliderAlpha >= 0 ? _nativeSliderAlpha : state.OrigTextPanelAlpha;
            var style = DialogueStyle.Resolve(cfg, native, state.OrigAuthorPanelAlpha);
            SetImageAlpha(state.TextPanelBg, style.Window);
            SetImageAlpha(state.AuthorNamePanelBg, style.Name);

            foreach (var lts in state.LegacyTexts)
            {
                if (lts.Text == null) continue;
                if (lts.IsName ? style.StyleName : style.StyleBody) ApplyLegacyReadability(lts);
                else RestoreLegacyReadability(lts);
            }

            foreach (var tts in state.TmpTexts)
            {
                if (tts.Text == null) continue;
                if (tts.IsName ? style.StyleName : style.StyleBody) ApplyTmpReadability(tts);
                else RestoreTmpReadability(tts);
            }
        }

        private static void ApplyLegacyReadability(LegacyTextState lts)
        {
            var text = lts.Text;
            var cfg = LilytransStore.Config;

            // OnAuthorChanged writes the native face after the author label.
            // Retain that face for restoration without capturing our own tint.
            var incoming = Rgb(text.color);
            if (!lts.Applied || incoming != lts.LastStyledRgb)
                lts.OriginalRgb = incoming;

            var targetRgb = lts.IsName ? _nameColor : _messageColor;
            lts.LastStyledRgb = Rgb(targetRgb);
            var cur = text.color;
            text.color = new Color(targetRgb.r, targetRgb.g, targetRgb.b, cur.a);

            bool styledOutline = false;
            if (lts.CircleOutline != null)
            {
                if (!lts.CircleOutlineCaptured)
                {
                    lts.CircleOutlineWasEnabled = lts.CircleOutline.enabled;
                    lts.CircleOutlineOriginalColor = ReadCircleColor(lts.CircleOutline);
                    lts.CircleOutlineOriginalDist = ReadCircleDist(lts.CircleOutline);
                    lts.CircleOutlineCaptured = true;
                }
                lts.CircleOutline.enabled = true;
                if (WriteCircleColor(lts.CircleOutline, _outlineColor))
                    styledOutline = true;
                if (cfg.OutlineDistance > 0f)
                    WriteCircleDist(lts.CircleOutline, cfg.OutlineDistance);
            }

            if (!styledOutline && lts.ExistingShadow is not Outline)
            {
                if (lts.AddedOutline == null)
                    lts.AddedOutline = text.gameObject.AddComponent<Outline>();
                if (lts.AddedOutline != null)
                {
                    lts.AddedOutline.enabled = true;
                    lts.AddedOutline.effectColor = _outlineColor;
                    float d = cfg.OutlineDistance > 0f ? cfg.OutlineDistance : 1.8f;
                    lts.AddedOutline.effectDistance = new Vector2(d, -d);
                    lts.AddedOutline.useGraphicAlpha = true;
                }
            }

            if (lts.ExistingShadow != null)
            {
                if (!lts.ShadowCaptured)
                {
                    lts.ShadowWasEnabled = lts.ExistingShadow.enabled;
                    lts.ShadowOriginalColor = lts.ExistingShadow.effectColor;
                    lts.ShadowOriginalDist = lts.ExistingShadow.effectDistance;
                    lts.ShadowCaptured = true;
                }
                lts.ExistingShadow.enabled = true;
                bool outline = lts.ExistingShadow is Outline;
                lts.ExistingShadow.effectColor = outline ? _outlineColor : new Color(0f, 0f, 0f, 0.85f);
                float d = outline && cfg.OutlineDistance > 0f ? cfg.OutlineDistance : 1.5f;
                lts.ExistingShadow.effectDistance = new Vector2(d, -d);
            }

            text.SetVerticesDirty();
            lts.Applied = true;
        }

        private static void RestoreLegacyReadability(LegacyTextState lts)
        {
            if (!lts.Applied) return;
            var text = lts.Text;
            if (Rgb(text.color) == lts.LastStyledRgb)
            {
                var cur = text.color;
                text.color = new Color(lts.OriginalRgb.r, lts.OriginalRgb.g, lts.OriginalRgb.b, cur.a);
            }
            if (lts.CircleOutline != null && lts.CircleOutlineCaptured)
            {
                lts.CircleOutline.enabled = lts.CircleOutlineWasEnabled;
                WriteCircleColor(lts.CircleOutline, lts.CircleOutlineOriginalColor);
                WriteCircleDist(lts.CircleOutline, lts.CircleOutlineOriginalDist);
            }
            if (lts.AddedOutline != null)
                lts.AddedOutline.enabled = false;
            if (lts.ExistingShadow != null && lts.ShadowCaptured)
            {
                lts.ExistingShadow.enabled = lts.ShadowWasEnabled;
                lts.ExistingShadow.effectColor = lts.ShadowOriginalColor;
                lts.ExistingShadow.effectDistance = lts.ShadowOriginalDist;
            }
            text.SetVerticesDirty();
            lts.Applied = false;
        }

        private static void ApplyTmpReadability(TmpTextState tts)
        {
            var text = tts.Text;
            var cfg = LilytransStore.Config;
            if (text.fontSharedMaterial == null) return;

            if (tts.Material != null && tts.Material != text.fontSharedMaterial)
            {
                RestoreTmpMaterial(tts);
                tts.Material = null;
            }

            if (tts.Material == null)
            {
                tts.Material = GetOrReuseTmpMaterial(text);
                if (tts.Material != null)
                {
                    tts.HasOrigFaceDilate = tts.Material.HasProperty("_FaceDilate");
                    if (tts.HasOrigFaceDilate) tts.OrigFaceDilate = tts.Material.GetFloat("_FaceDilate");
                    tts.HasOrigOutlineWidth = tts.Material.HasProperty("_OutlineWidth");
                    if (tts.HasOrigOutlineWidth) tts.OrigOutlineWidth = tts.Material.GetFloat("_OutlineWidth");
                    tts.HasOrigOutlineSoftness = tts.Material.HasProperty("_OutlineSoftness");
                    if (tts.HasOrigOutlineSoftness) tts.OrigOutlineSoftness = tts.Material.GetFloat("_OutlineSoftness");
                    tts.HasOrigOutlineColor = tts.Material.HasProperty("_OutlineColor");
                    if (tts.HasOrigOutlineColor) tts.OrigOutlineColor = tts.Material.GetColor("_OutlineColor");
                    tts.HasOrigOutlineKeyword = tts.HasOrigOutlineWidth;
                    if (tts.HasOrigOutlineKeyword) tts.OrigOutlineKeyword = HasKeyword(tts.Material, "OUTLINE_ON");
                }
            }

            if (tts.Material != null)
            {
                if (tts.HasOrigFaceDilate) tts.Material.SetFloat("_FaceDilate", cfg.FaceDilate);
                if (tts.HasOrigOutlineWidth)
                {
                    tts.Material.SetFloat("_OutlineWidth", cfg.OutlineWidth);
                    tts.Material.EnableKeyword("OUTLINE_ON");
                }
                if (tts.HasOrigOutlineSoftness) tts.Material.SetFloat("_OutlineSoftness", cfg.OutlineSoftness);
                if (tts.HasOrigOutlineColor) tts.Material.SetColor("_OutlineColor", _outlineColor);
            }

            // OnAuthorChanged writes the native face after the author label.
            // Retain that face for restoration without capturing our own tint.
            var incoming = Rgb(text.color);
            if (!tts.Applied || incoming != tts.LastStyledRgb)
                tts.OriginalRgb = incoming;
            var targetRgb = tts.IsName ? _nameColor : _messageColor;
            tts.LastStyledRgb = Rgb(targetRgb);
            var cur = text.color;
            text.color = new Color(targetRgb.r, targetRgb.g, targetRgb.b, cur.a);
            RefreshTmpMesh(text);
            tts.Applied = true;
        }

        private static void RestoreTmpReadability(TmpTextState tts)
        {
            if (!tts.Applied) return;
            RestoreTmpMaterial(tts);
            if (tts.Text != null)
            {
                var cur = tts.Text.color;
                if (Rgb(cur) == tts.LastStyledRgb)
                    tts.Text.color = new Color(tts.OriginalRgb.r, tts.OriginalRgb.g, tts.OriginalRgb.b, cur.a);
                RefreshTmpMesh(tts.Text);
            }
            tts.Applied = false;
        }

        private static void RestoreTmpMaterial(TmpTextState tts)
        {
            var mat = tts.Material;
            if (mat == null) return;
            if (tts.HasOrigFaceDilate) mat.SetFloat("_FaceDilate", tts.OrigFaceDilate);
            if (tts.HasOrigOutlineWidth) mat.SetFloat("_OutlineWidth", tts.OrigOutlineWidth);
            if (tts.HasOrigOutlineSoftness) mat.SetFloat("_OutlineSoftness", tts.OrigOutlineSoftness);
            if (tts.HasOrigOutlineColor) mat.SetColor("_OutlineColor", tts.OrigOutlineColor);
            if (tts.HasOrigOutlineKeyword)
            {
                if (tts.OrigOutlineKeyword) mat.EnableKeyword("OUTLINE_ON");
                else mat.DisableKeyword("OUTLINE_ON");
            }
        }

        private static Material GetOrReuseTmpMaterial(TextMeshProUGUI text)
        {
            var source = text.fontSharedMaterial;
            var instance = text.m_fontMaterial;
            if (instance != null && instance != source)
            {
                instance.shader = source.shader;
                instance.CopyPropertiesFromMaterial(source);
                text.fontSharedMaterial = instance;
                return instance;
            }
            return text.fontMaterial;
        }

        private static void RefreshTmpMesh(TextMeshProUGUI text)
        {
            text.UpdateMeshPadding();
            text.havePropertiesChanged = true;
            text.SetVerticesDirty();
            text.SetMaterialDirty();
        }

        private static bool HasKeyword(Material mat, string kw)
        {
            var keywords = mat.shaderKeywords;
            if (keywords == null) return false;
            for (int i = 0; i < keywords.Length; i++)
                if (keywords[i] == kw) return true;
            return false;
        }

        private static Color ReadCircleColor(Il2Cpp.CircleOutline mb) => mb.m_EffectColor;
        private static bool WriteCircleColor(Il2Cpp.CircleOutline mb,Color c)
        {
            mb.m_EffectColor=c;
            return true;
        }
        private static float ReadCircleDist(Il2Cpp.CircleOutline mb) => mb.m_EffectDistance;
        private static void WriteCircleDist(Il2Cpp.CircleOutline mb,float d) => mb.m_EffectDistance=d;

        private static void SetImageAlpha(Image img, float alpha)
        {
            if (img == null) return;
            var c = img.color;
            if (Math.Abs(c.a - alpha) < 0.001f) return;
            c.a = alpha;
            img.color = c;
        }

        private static Color Rgb(Color c) => new Color(c.r, c.g, c.b, 1f);
        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
    }
}
