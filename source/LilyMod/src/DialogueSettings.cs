using System.Text.Json;
using System.Text.Json.Nodes;

namespace LilyMod;

internal sealed record DialogueOptions(string DisplayLanguage,string LegacyFontMode,float DialogueWindowAlpha,
    float DialogueAuthorNameAlpha,bool EnableTextReadability,float ReadabilityAlphaThreshold)
{
    internal static DialogueOptions From(LilyModConfig c)=>new(c.DisplayLanguage,c.LegacyFontMode,c.DialogueWindowAlpha,
        c.DialogueAuthorNameAlpha,c.EnableTextReadability,c.ReadabilityAlphaThreshold);
    internal void Apply(LilyModConfig c)
    {
        c.DisplayLanguage=DisplayLanguage;
        c.LegacyFontMode=LegacyFontMode;
        c.DialogueWindowAlpha=DialogueWindowAlpha;
        c.DialogueAuthorNameAlpha=DialogueAuthorNameAlpha;
        c.EnableTextReadability=EnableTextReadability;
        c.ReadabilityAlphaThreshold=ReadabilityAlphaThreshold;
    }
    internal bool Valid => DisplayLanguage is "ja" or "ko" && LegacyFontMode is "classic" or "medium" or "auto" or "bold" or "regular" &&
        Alpha(DialogueWindowAlpha) && Alpha(DialogueAuthorNameAlpha) && ReadabilityAlphaThreshold is >=0 and <=1;
    static bool Alpha(float f)=> f==-1 || f is >=0 and <=1;
    internal JsonObject Fields()=>JsonSerializer.SerializeToNode(this).AsObject();
}

// The disk baseline, session override and modal draft have independent lifetimes.
// Only fields touched in this edit are committed, even after a session-only edit.
internal sealed class DialogueEdit
{
    readonly string path;
    readonly JsonObject original;
    readonly bool hadFile;
    internal readonly DialogueOptions Start;
    internal DialogueOptions Draft { get; private set; }
    internal bool Closed {get;private set;}
    static JsonObject Read(string file)=>File.Exists(file)
        ? JsonNode.Parse(File.ReadAllText(file))?.AsObject() ?? throw new InvalidDataException() : new();
    internal DialogueEdit(string file,LilyModConfig config)
    {
        path=file;
        hadFile=File.Exists(path);
        Start=Draft=DialogueOptions.From(config);
        original=Read(path);
    }
    internal void Preview(DialogueOptions next,LilyModConfig config)
    {
        if (Closed || next?.Valid!=true) throw new InvalidDataException();
        Draft=next;
        next.Apply(config);
    }
    internal void Cancel(LilyModConfig config)
    {
        if (Closed)return;
        Start.Apply(config);
        Closed=true;
    }
    internal void Accept(LilyModConfig config,bool persist,DialogueOptions saved)
    {
        if (Closed || !Draft.Valid)throw new InvalidOperationException();
        if (persist) {
            if(hadFile && !File.Exists(path))throw new IOException("Settings file removed during edit");
            var current=Read(path);
            var savedFields=saved.Fields();
            var changes=Draft.Fields().Where(pair=>!JsonNode.DeepEquals(pair.Value,savedFields[pair.Key])).ToArray();
            foreach(var pair in changes) {
                if (!JsonNode.DeepEquals(current[pair.Key],original[pair.Key]) &&
                    !JsonNode.DeepEquals(current[pair.Key],pair.Value)) throw new IOException("Concurrent setting change");
                current[pair.Key]=pair.Value.DeepClone();
            }
            if (changes.Length>0)
                LilytransStore.AtomicWriteBytes(path,JsonSerializer.SerializeToUtf8Bytes(current,new JsonSerializerOptions{WriteIndented=true}));
        }
        Draft.Apply(config);
        Closed=true;
    }
}
