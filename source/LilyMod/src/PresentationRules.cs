namespace LilyMod;

internal enum TextFace { Original, Classic, Medium, Bold, Regular }

internal static class PresentationRules
{
    internal static bool SharedBattleStart(string path,string name,int count) =>
        count==4 && name is ("Battle_Start_Text_Sen" or "Battle_Start_Text_Tou" or
            "Battle_Start_Text_Kai" or "Battle_Start_Text_Shi") &&
        path=="ArenaCanvas/parent/Battle_Start_UI/"+name;

    internal static string Mode(string value) => value?.Trim().ToLowerInvariant() switch {
        "bold" => "bold", "regular" => "regular", "medium" => "medium", "auto" => "auto", _ => "classic"
    };

    internal static bool NameField(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        string key = name.Replace("_","").Replace("-","").Replace(" ","");
        return Has(key, "playername", "username", "nickname", "profilename", "inputname", "inputmessage",
            "nameinput", "playercomment", "usercomment", "profilemessage", "guildname", "teamname");
    }

    // Only explicit personal fields. "user_character_list[*].name" is game data.
    internal static bool PersonalPath(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        var key=path.Replace("_","").Replace("[*]","").Replace("[]","").ToLowerInvariant();
        var leaf=key[(key.LastIndexOf('.')+1)..];
        return leaf is "username" or "playername" or "nickname" or "teamname" or "guildname"
            or "profilemessage" or "usercomment" or "playercomment" ||
            (leaf is "name" or "comment" or "message") &&
            key.Split('.').Any(k=>k is "player" or "user" or "userdata" or "userprofile" or "playerdata");
    }

    internal static bool PrivateText(string value, string player)
        => !string.IsNullOrWhiteSpace(player) && !string.IsNullOrEmpty(value)
            && (value.Trim().Equals(player,StringComparison.Ordinal) ||
                (player.Length > 1 && value.Contains(player,StringComparison.Ordinal)));

    private static bool Has(string value, params string[] parts)
    {
        foreach (var part in parts)
            if (value.Contains(part,StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    internal static TextFace Select(string mode, string font, string owner, string text, int size, bool bold)
    {
        if (string.IsNullOrEmpty(text) || !text.Any(c => c >= '가' && c <= '힣' || c >= 'ㄱ' && c <= 'ㅣ'))
            return TextFace.Original;
        if (mode=="classic" || string.IsNullOrEmpty(font)) return TextFace.Classic;
        string key = font.Replace(" ","").Replace("-","").Replace("_","");
        // Only the original family measured in the prefabs qualifies. No restyling of POP or symbol fonts.
        bool button=owner.StartsWith("ButtonLabel",StringComparison.OrdinalIgnoreCase);
        if (!key.StartsWith("MPLUSRounded1c",StringComparison.OrdinalIgnoreCase) ||
            Has(owner,"damage","symbol","counter","number","particle") || (!button && Has(owner,"icon")) ||
            Has(text,"<sprite","<quad","<font","<b>") || text.Any(c=>c is >= '\uE000' and <= '\uF8FF'))
            return TextFace.Classic;
        if (mode=="regular") return TextFace.Regular;
        if (mode=="bold") return TextFace.Bold;
        if (mode=="medium" || size<15 || text.Length>18 || text.IndexOfAny(['\r','\n','<'])>=0)
            return TextFace.Medium;
        if (button || Has(owner,"PopupWindowBase") && owner.StartsWith("CommonOutline",StringComparison.OrdinalIgnoreCase))
            return TextFace.Bold;
        if (Has(owner,"detail","description","explain","message","body","profile","comment","info","content"))
            return TextFace.Medium;
        return bold || Has(owner,"title","name","tab","button","btn","label","header","caption","status")
            ? TextFace.Bold : TextFace.Medium;
    }
}
