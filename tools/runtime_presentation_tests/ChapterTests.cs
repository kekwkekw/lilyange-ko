using LilyMod;
using UnityEngine;
using UnityEngine.UI;

static class ChapterTests
{
    internal static void Run(Action<bool,string> check)
    {
        var label = new Text { Id = 91001, fontSize = 35 };
        label.transform.name = "QuestNamber";
        label.transform.parent = new Transform { name = "Title" };
        var original = label.font;
        const string title = "메인 퀘스트 제1부 8장";
        void Set(string value) => LegacyTypography.Apply(label, value);
        bool Overflow() => label.verticalOverflow == VerticalWrapMode.Overflow;

        Set(title);
        check(Overflow() && label.font != original && label.fontSize == 35, "chapter enables overflow without shrinking");
        Set(title);
        check(Overflow(), "repeat keeps chapter overflow");
        Set("メインクエスト 第1部 8章");
        check(!Overflow() && label.font == original, "original title restores Japanese face and clipping");
        Set(title);
        Set("다른 제목");
        check(!Overflow(), "unrelated Korean title restores clipping");
        Set(title);
        LegacyTypography.Restore();
        check(!Overflow() && label.font == original, "restore releases title");
        label.verticalOverflow = VerticalWrapMode.Overflow;
        Set(title);
        Set("");
        check(Overflow(), "preserve game-owned overflow");
        label.verticalOverflow = VerticalWrapMode.Truncate;
        label.transform.name = "Else";
        Set(title);
        check(!Overflow(), "exclude other labels");
        label.transform.name = "QuestNamber";
        label.transform.parent.name = "Else";
        Set(title);
        check(!Overflow(), "exclude other parents");
        label.transform.parent.name = "Title";
        Set("메인 퀘스트 제1부\n8장");
        check(!Overflow(), "exclude multiline title");
        LegacyTypography.Apply(label, title, true, true);
        check(!Overflow(), "exclude protected text");
        LegacyTypography.Restore();
        check(LegacyTypography.Active == 0, "chapter test releases all owned labels");
    }
}
