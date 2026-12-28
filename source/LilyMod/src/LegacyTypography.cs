using UnityEngine;
using UnityEngine.UI;

namespace LilyMod;

// Only borrowed fonts/styles that still belong to us may be restored.
internal static class LegacyTypography
{
    sealed record Lease(Text Label, Font Original, FontStyle Style, Font Applied, FontStyle AppliedStyle, bool Raised);
    static readonly Dictionary<int,Lease> Leases = new();
    static readonly Dictionary<TextFace,Font> Fonts = new();
    internal static readonly Dictionary<TextFace,string> Status = new();
    internal static int Active => Leases.Count;
    static readonly Dictionary<TextFace,long> RetryAt = new();
    internal static Font SettingsFont {
        get {
            // Unity destroys the native font without nulling its managed wrapper.
            var font=Resolve(TextFace.Bold);
            if(font==null)font=Resolve(TextFace.Medium);
            if(font==null)font=FontPatch.KoreanOsFont;
            return font!=null ? font : null;
        }
    }
    internal static void CheckFonts()
    {
        // Check only the small face cache. Do not walk the UI on healthy frames.
        bool stale=false;
        foreach(var pair in Fonts)
            if (pair.Value==null && (!ReferenceEquals(pair.Value,null) ||
                RetryAt.TryGetValue(pair.Key,out long due) && Environment.TickCount64>=due)) {
                stale=true;
                break;
            }
        if(!stale)return;
        foreach(var face in Fonts.Keys.ToArray()) {
            var old=Fonts[face];
            if(old!=null)continue;
            if(Resolve(face)!=null || !ReferenceEquals(old,null))LilytransStore.PendingUiReload=true;
        }
    }
    static Font Cache(TextFace face,Font font)
    {
        if(font==null) {
            font=null;
            RetryAt[face]=Environment.TickCount64+30000;
        } else RetryAt.Remove(face);
        Fonts[face]=font;
        RuntimeModules.Changed();
        return font;
    }
    static Font Resolve(TextFace face)
    {
        if (face is not (TextFace.Medium or TextFace.Bold or TextFace.Regular)) return null;
        if (Fonts.TryGetValue(face, out var font)) {
            if(font!=null)return font;
            if(ReferenceEquals(font,null) && RetryAt.TryGetValue(face,out long due) && Environment.TickCount64<due)return null;
            // One setter may notice the loss before already-visible sibling labels do.
            LilytransStore.PendingUiReload=true;
        }
        if (face==TextFace.Regular) {
            font=FontPatch.TryBundledFace("NotoSansKR-Regular.ttf");
            if(font==null)font=FontPatch.KoreanOsFont;
            if(font!=null)font.hideFlags=HideFlags.HideAndDontSave;
            Status[face]=font==null?"unavailable":"loaded";
            return Cache(face,font);
        }
        string hash = face==TextFace.Medium
            ? "4BC711AB4761DC452B67AC0002F3F0A94F96EE31B7730CC2EB713C1DE05B9B3B"
            : "796587D75F77924294637CA3C2E0A79A5B257A1F753F99A24AA046F87DAA62EB";
        try {
            string path = Path.Combine(LilytransStore.RootDir,"fonts","ResourceHanRoundedKR-"+face+".ttf");
            bool exists=File.Exists(path);
            bool valid=exists && LilytransStore.Verified(path,hash);
            font=valid ? FontPatch.TryCreateFontFromPath(path) : FontPatch.TryBundledFace(Path.GetFileName(path));
            if(font==null) Status[face]=!exists?"missing":valid?"unavailable":"invalid";
            else {
                if (!font.HasCharacter('가') || !font.HasCharacter('힣'))
                    throw new InvalidDataException();
                font.hideFlags=HideFlags.HideAndDontSave;
                Status[face]="loaded";
            }
        } catch (Exception ex) { Status[face]=ex.GetType().Name; font=null; }
        return Cache(face,font);
    }

    internal static void ForgetMisses()
    {
        foreach(var face in Fonts.Keys.ToArray())
            if (Fonts[face]==null) { Fonts.Remove(face); Status.Remove(face); RetryAt.Remove(face); }
    }

    internal static void Prune()
    {
        foreach (var pair in Leases.ToArray()) if (pair.Value.Label==null) Leases.Remove(pair.Key);
    }

    internal static bool Owns(int id) => Leases.ContainsKey(id);
    internal static void Apply(Text label,string value,bool fallbackOnly=false,bool protectedHangul=false)
    {
        int id=label.GetInstanceID();
        Leases.TryGetValue(id,out var old);
        bool hangul=fallbackOnly ? protectedHangul : LilytransStore.ContainsHangul(value);
        if (old==null && !hangul) return;
        // QuestNamber is the game's spelling. Its 500 x 50 label truncates
        // even the first line with Korean font metrics at 35 px.
        bool raised=old!=null && old.Label==label && old.Raised &&
            label.verticalOverflow==VerticalWrapMode.Overflow;
        bool chapter=hangul && !fallbackOnly && value!=null &&
            value.StartsWith("메인 퀘스트 제",StringComparison.Ordinal) &&
            value.EndsWith("장",StringComparison.Ordinal) && !value.Contains('\n') &&
            label.name=="QuestNamber" && label.transform.parent?.name=="Title";
        if (chapter && label.verticalOverflow==VerticalWrapMode.Truncate) {
            label.verticalOverflow=VerticalWrapMode.Overflow;
            raised=true;
        } else if (!chapter && raised) {
            label.verticalOverflow=VerticalWrapMode.Truncate;
            raised=false;
        }
        Font current=label.font;
        FontStyle style=label.fontStyle;
        if (old!=null && (old.Label==null || old.Label!=label || old.Applied!=current)) {
            Leases.Remove(id);
            old=null;
        }
        Font original=old==null ? current : old.Original;
        FontStyle baseStyle=old!=null && old.AppliedStyle==style ? old.Style : style;
        Font target=original;
        FontStyle targetStyle=baseStyle;
        // Dynamic Android fonts may report fallback glyphs as native coverage.
        // Select approved MPLUS roles first, preserve unrelated Korean fonts.
        if (hangul) {
            string owner=label.name??"";
            if (label.transform.parent!=null) owner+=" "+label.transform.parent.name;
            var request=fallbackOnly ? TextFace.Classic : PresentationRules.Select(LilytransStore.Config.LegacyFontMode,original==null ? null : original.name,
                owner,value,label.fontSize,baseStyle is FontStyle.Bold or FontStyle.BoldAndItalic);
            var rounded=Resolve(request);
            if (rounded==null && request==TextFace.Bold) rounded=Resolve(TextFace.Medium);
            if (rounded!=null) {
                target=rounded;
                targetStyle=baseStyle is FontStyle.Italic or FontStyle.BoldAndItalic ? FontStyle.Italic : FontStyle.Normal;
            } else if (FontPatch.KoreanOsFont!=null && (original==null || !original.HasCharacter('가')))
                target=FontPatch.KoreanOsFont;
        }
        if (target!=current) label.font=target;
        if (targetStyle!=style) label.fontStyle=targetStyle;
        if (target==original && targetStyle==baseStyle && !raised) Leases.Remove(id);
        else if (old==null || old.Applied!=target || old.Style!=baseStyle || old.AppliedStyle!=targetStyle || old.Raised!=raised)
            Leases[id]=new(label,original,baseStyle,target,targetStyle,raised);
    }

    internal static void Restore()
    {
        foreach (var item in Leases.Values.ToArray())
            try { if (item.Label!=null) Apply(item.Label,""); } catch { }
        Leases.Clear();
    }
}
