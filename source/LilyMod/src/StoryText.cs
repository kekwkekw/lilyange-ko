namespace LilyMod;

// Only immutable script coordinates and original strings are retained. No actor,
// voice, roll-back or choice objects are edited or serialized by this layer.
internal readonly record struct StorySpot(string Script,int Line,int Inline)
{
    internal bool Valid => !string.IsNullOrEmpty(Script) && Line>=0 && Inline>=0;
}
internal sealed record StoryPart(string Source,StorySpot Spot=default,string Player="",string Kind="literal",string Template=null)
{
    internal string Render()
    {
        if (string.IsNullOrEmpty(Source) || LilytransStore.OriginalUi) return Source;
        if (Kind=="line" && Spot.Valid)
            return LilytransStore.TryTranslateScenario(Spot.Script,Spot.Line,Spot.Inline,Source,Player,Template,out var text)
                && !string.IsNullOrEmpty(text) ? text : Source;
        if (PresentationRules.PrivateText(Source,Player) || PresentationRules.PrivateText(Source,NaninovelPatch.GetCachedPlayerName())) return Source;
        if (Kind=="name" && LilytransStore.TryTranslateName(Source,out var name) && !string.IsNullOrEmpty(name)) return name;
        if (Kind=="choice" && LilytransStore.TryTranslateUi(Source,out var choice) && !string.IsNullOrEmpty(choice)) return choice;
        return Source;
    }
}
internal sealed record StoryText(long Turn,StoryPart[] Parts)
{
    internal string Source => string.Concat(Parts.Select(x=>x.Source));
    internal string Render()=>string.Concat(Parts.Select(x=>x.Render()));
    internal bool Live(long turn,string observed,string last,bool revealing,float progress)
        => Turn==turn && observed==last && !revealing && progress>=0.99999f;
    internal static StoryText Join(long turn,StoryText previous,string shown,string incoming,StoryPart part)
    {
        if (string.IsNullOrEmpty(part.Source) || incoming==null || !incoming.EndsWith(part.Source,StringComparison.Ordinal)) return null;
        string prefix=incoming[..^part.Source.Length];
        if (prefix.Length==0) return new(turn,[part]);
        if (previous!=null && previous.Parts.Length<256) {
            foreach (string start in new[]{shown,previous.Source}) {
                if (string.IsNullOrEmpty(start) || !prefix.StartsWith(start,StringComparison.Ordinal)) continue;
                string gap=prefix[start.Length..];
                if (string.IsNullOrWhiteSpace(gap)) return new(turn,[..previous.Parts,new(gap),part]);
            }
        }
        return string.IsNullOrWhiteSpace(prefix) ? new(turn,[new(prefix),part]) : null;
    }
    // The game's backlog puts selection markers and colour tags around choices.
    // Keep those literals and accept only complete known labels outside tags.
    internal static StoryText Choices(string source,IEnumerable<string> choices,string player)
    {
        if(string.IsNullOrEmpty(source))return null;
        var keys=choices.Where(x=>!string.IsNullOrEmpty(x)).Distinct().OrderByDescending(x=>x.Length).ToArray();
        var parts=new List<StoryPart>();
        int start=0;
        for(int i=0;i<source.Length;) {
            if(source[i]=='<' && source.IndexOf('>',i) is int end && end>i) {i=end+1;continue;}
            // A word inside a longer label is not a choice. Keep decorations,
            // selection marks, whitespace and rich text outside the match.
            var key=keys.FirstOrDefault(k=>source.AsSpan(i).StartsWith(k,StringComparison.Ordinal) &&
                (i==0 || !char.IsLetterOrDigit(source[i-1]) || !char.IsLetterOrDigit(k[0])) &&
                (i+k.Length==source.Length || !char.IsLetterOrDigit(source[i+k.Length]) || !char.IsLetterOrDigit(k[^1])));
            if (key==null) {i++; continue;}
            if (i>start)parts.Add(new(source[start..i]));
            parts.Add(new(key,default,player,"choice"));
            i+=key.Length;
            start=i;
        }
        if(parts.Count==0)return null;
        if(start<source.Length)parts.Add(new(source[start..]));
        return new(0,parts.ToArray());
    }
}
