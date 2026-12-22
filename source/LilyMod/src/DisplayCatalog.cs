using System.Text.RegularExpressions;

namespace LilyMod;

[Flags]
internal enum Area { None=0, Gacha=1, Profile=2, Rates=4, Book=8, Character=16, Skill=32, Equipment=64 }
internal enum Field { Unknown, Name, Title, Banner, Date, RateNote, Origin, Birthday, Height, Weight, Artist, Voice,
    Bio, Quote, SkillTitle, EffectName, EffectBody, GearName, GearBody, Numeric, HistoryResult }
internal readonly record struct Slot(Area Area,Field Field,string Path=null);

// This index references approved Japanese keys. It never indexes Korean outputs or retains a response.
internal sealed class DisplayCatalog
{
    internal static Slot Classify(string endpoint,string path)
    {
        if (string.IsNullOrEmpty(path) || PresentationRules.PersonalPath(path)) return default;
        var area=endpoint switch {
            "/gacha_index"=>Area.Gacha, "/gacha_charainfo"=>Area.Profile, "/gacha_rate"=>Area.Rates,
            "/character_book_index"=>Area.Book, "/character_index"=>Area.Character,
            "/character_ability_info"=>Area.Skill, "/equipment_book_index"=>Area.Equipment, _=>Area.None
        };
        if (area==Area.None) return default;
        string p=path.Replace("[]","[*]");
        Field field=p switch {
            "gacha_canvas.gacha_list[*].name" when area==Area.Gacha=>Field.Title,
            "gacha_canvas.gacha_list[*].banner_date" when area==Area.Gacha=>Field.Banner,
            "m_gacha.name" when area==Area.Rates=>Field.Title,
            "m_gacha.limit_date" when area==Area.Rates=>Field.Date,
            "info_text[*].text" when area==Area.Rates=>Field.RateNote,
            "characters_book[*].chara_name" when area==Area.Book=>Field.Name,
            "characters_book[*].character_info[*].text" when area==Area.Book=>Field.Bio,
            "character_index_canvas.user_character_list[*].name" when area==Area.Character=>Field.Name,
            "chara_list[*].chara_name" or "chara_list[*].name" when area==Area.Profile=>Field.Name,
            _=>Field.Unknown
        };
        if (area==Area.Profile && p.StartsWith("album_list[*].",StringComparison.Ordinal))
            field=p[14..] switch {
                "from"=>Field.Origin,"birthday"=>Field.Birthday,"height"=>Field.Height,"weight"=>Field.Weight,
                "illust"=>Field.Artist,"cv"=>Field.Voice,"description"=>Field.Bio,"word"=>Field.Quote,_=>Field.Unknown
            };
        if (area==Area.Rates && (p.StartsWith("gacha_rate.") || p.StartsWith("step_list[*]."))) {
            if (p.EndsWith(".character_list[*].name")) field=Field.Name;
            else if (p.EndsWith(".msg") || p.EndsWith(".name")) field=Field.RateNote;
        }
        if (area==Area.Equipment && p.StartsWith("equipment_book[*].") ||
            area==Area.Character && (p.StartsWith("character_index_canvas.character_equipment_list[*][*].") ||
            p.StartsWith("character_index_canvas.user_equipment_list[*].")))
            field=p.EndsWith(".name") ? Field.GearName : p.EndsWith(".description") ? Field.GearBody : Field.Unknown;
        if (area==Area.Skill && (p.StartsWith("ult_list[*].") || p.StartsWith("passive_list[*].")) ||
            area is Area.Book or Area.Profile or Area.Character &&
            (p.Contains("ult_group.") || p.Contains("passive_group."))) {
            if (p.EndsWith(".ability_name")) field=Field.SkillTitle;
            if (p.Contains(".ability_set")) {
                if (p.EndsWith(".name")) field=Field.EffectName;
                if (p.EndsWith(".description")) field=Field.EffectBody;
            }
        }
        return field==Field.Unknown ? default : new(area,field,path);
    }

    sealed record Choice(Slot Slot,string Text);
    readonly Dictionary<string,List<Choice>> bySource=new(StringComparer.Ordinal);
    // Only remember a source that occurs in the approved index. Store no other server strings.
    readonly HashSet<string> observed=new(StringComparer.Ordinal);

    internal static DisplayCatalog Build(Dictionary<string,Dictionary<string,Dictionary<string,string>>> api)
    {
        var result=new DisplayCatalog();
        foreach(var (endpoint,paths) in api)
            foreach(var (path,table) in paths) {
                var slot=Classify(endpoint,path);
                if (slot==default) continue;
                foreach(var (source,ko) in table) {
                    if (string.IsNullOrWhiteSpace(source) || string.IsNullOrEmpty(ko) || source==ko) continue;
                    if (!result.bySource.TryGetValue(source,out var options)) result.bySource[source]=options=new(1);
                    options.Add(new(slot,ko));
                }
            }
        return result;
    }

    internal void Inherit(DisplayCatalog previous)
    {
        foreach (string key in previous.observed) if (bySource.ContainsKey(key)) observed.Add(key);
    }

    internal bool Observe(string source)
    {
        if (!bySource.ContainsKey(source)) return false;
        observed.Add(source);
        return true;
    }

    internal string Find(string source,Slot requested, out bool ambiguous)
    {
        ambiguous=false;
        if (requested.Field==Field.Unknown && !observed.Contains(source)) return null;
        if (!bySource.TryGetValue(source,out var options)) return null;
        string result=null;
        int best=0;
        foreach (var choice in options) {
            if (requested.Field!=Field.Unknown && requested.Field!=choice.Slot.Field) continue;
            int score=choice.Slot.Path==requested.Path ? 3 : choice.Slot.Area==requested.Area ? 2 : 1;
            if (score>best) { best=score; result=choice.Text; ambiguous=false; }
            else if (score==best && result!=choice.Text) ambiguous=true;
        }
        return ambiguous ? null : result;
    }
}

public static partial class LilytransStore
{
    static DisplayCatalog displayCatalog=new();
    internal static volatile Area PresentationAreas=Area.None;
    internal static bool OriginalUi => Config.DisplayLanguage=="ja";
    internal static string DisplayLanguage(string value) => string.Equals(value?.Trim(),"ja",StringComparison.OrdinalIgnoreCase) ? "ja" : "ko";

    internal static bool KnownCharacter(string source,Slot slot)
    {
        if (slot.Field!=Field.Name || source==null)return false;
        lock(Gate)return displayCatalog.Find(source,slot,out _)!=null;
    }

    // The network callback always hands the game exactly its own input. Reuse the
    // approved endpoint/path matcher to collect only known display pairs. Never
    // attempt to reconstruct a Japanese original from a Korean string.
    static readonly Dictionary<string,string> apiLabels=new(StringComparer.Ordinal);
    static readonly Dictionary<(string ep,string key),string> scopedApi=new();
    // A cached gift history may render before the next /present_index. Keep
    // these exact strings local to that window, never in the global fallback.
    static readonly Dictionary<string,string> presentLabels=new(StringComparer.Ordinal);
    // Retain the matching route alongside each observed display key, never the response
    // or the previous Korean output. A new generation must approve the same path again.
    static readonly HashSet<(string ep,string path,string source)> observedLabels=new();
    internal static bool ContextLabel<T>(string source,T component,Func<T,string> owner,out string ko)
    {
        ko=null;
        if(OriginalUi || !Config.EnableApiTranslation)return false;
        string key=source.Replace("\r\n","\n");
        lock(Gate) {
            if(presentLabels.TryGetValue(key,out var gift) && !string.IsNullOrEmpty(gift) &&
               !scopedApi.ContainsKey(("/present_index",key)) && owner(component)=="/present_index") {
                ko=gift;
                return true;
            }
            if(!apiLabels.TryGetValue(key,out var value) ||
                (!string.IsNullOrEmpty(value) && (!_ui.TryGetValue(key,out var ui) || ui==value)))return false;
            var route=owner(component);
            if(route==null)return false;
            // Conflicting current entries (null) may use the public UI wording.
            // A withdrawn route (empty) explicitly asks to preserve the original.
            return scopedApi.TryGetValue((route,key),out ko) && ko!=null;
        }
    }
    static void ObserveLabel(string ep,string path,string source,string ko)
    {
        if(string.IsNullOrWhiteSpace(source) || source.Length>8192 || string.IsNullOrEmpty(ko) || ko==source)return;
        if(observedLabels.Count<131072)observedLabels.Add((ep,path,source));
        IndexLabel(ep,path,source,ko);
    }
    static void ReindexLabels()
    {
        apiLabels.Clear();
        scopedApi.Clear();
        presentLabels.Clear();
        if(_apiDict.TryGetValue("/present_index",out var present)) {
            foreach(var (field,map) in present) {
                if(field is not ("present_list[*].name" or "present_list[*].description" or
                                 "present_list[*].msg" or "present_list[*].date")) continue;
                foreach(var (key,ko) in map) {
                    // The approved English title Poison・Sweet・Festival retains
                    // its separators. Do not reject it as untranslated katakana.
                    if(string.IsNullOrWhiteSpace(ko) || !ContainsJapanese(key) ||
                       ContainsJapanese(ko.Replace("・",""))) continue;
                    presentLabels[key]=presentLabels.TryGetValue(key,out var prior) && prior!=ko ? null : ko;
                }
            }
        }
        foreach(var (ep,path,source) in observedLabels) {
            bool approved=false;
            void Candidate(string ko) {
                if(string.IsNullOrEmpty(ko) || source==ko)return;
                approved=true;
                IndexLabel(ep,path,source,ko);
            }
            void ReplayRoute(string route) {
                if (_apiDict.TryGetValue(route,out var paths) && paths.TryGetValue(path,out var map) && map.Count!=0 &&
                    (PresentationAreas & DisplayCatalog.Classify(ep,path).Area)==0)
                    Candidate(ApiValue(map,source,IsCrossFallbackPath(path)));
                if (!_apiTemplates.TryGetValue(route,out var rules))return;
                foreach (var rule in rules) {
                    if (rule.CompiledRegex==null || rule.Paths==null || !rule.Paths.Contains(path))continue;
                    if (rule.Id=="gacha_remaining_days" && (PresentationAreas & Area.Gacha)!=0 &&
                        DisplayCatalog.Classify(ep,path).Field==Field.Banner)continue;
                    Candidate(ApiTemplateValue(rule,ep,path,source));
                }
            }
            ReplayRoute(ep);
            ReplayRoute("*");
            if(!approved)IndexLabel(ep,path,source,string.Empty);
        }
    }
    static void IndexLabel(string ep,string path,string source,string ko)
    {
        string key=source.Replace("\r\n","\n");
        void Add(string route) {
            if(scopedApi.TryGetValue((route,key),out var seen)) {
                if(seen!=ko)scopedApi[(route,key)]=null;
            } else if(scopedApi.Count<131072)scopedApi[(route,key)]=ko;
        }
        Add(ep);
        if(ep=="/mission_index") {
            if(path.StartsWith("weekly_list["))Add(ep+"/weekly");
            if(path.StartsWith("mission_category_list["))Add(ep+"/category");
        }
        if(apiLabels.TryGetValue(key,out var prior)) {
            if(prior!=ko)apiLabels[key]=null; // no guessing between conflicting fields
        } else if(apiLabels.Count<65536) apiLabels[key]=ko;
    }
    static bool ApiLabel(string source,out string ko)
    {
        ko=null;
        return Config.EnableApiTranslation && apiLabels.TryGetValue(source,out ko) && !string.IsNullOrEmpty(ko) && ko!=source;
    }
    internal static string PrepareDisplayJson(string endpoint,string json)
    {
        lock(Gate) {
            TranslateApiJsonCurrent(endpoint,json,PresentationAreas,observeOnly:true);
            return json;
        }
    }

    static readonly Regex Badge=new(@"\A(?<open><color=#[0-9a-fA-F]{6}(?:[0-9a-fA-F]{2})?>)?あと\s*(?<days>[0-9]{1,5})\s*(?<unit>日|時間|分|秒)(?(open)</color>)\z", RegexOptions.CultureInvariant);
    static readonly Regex LastPull=new(@"\A([0-9]{1,4})回\(([0-9]{1,4})回目\)\z",RegexOptions.CultureInvariant);
    static readonly Regex EndTime=new(@"\A(?<when>(?:[0-9]{4}/)?[0-9]{1,2}/[0-9]{1,2} +[0-9]{1,2}:[0-9]{2}) *まで\z",RegexOptions.CultureInvariant);
    static readonly Regex DigitsAndTags=new(@"<[^<>\r\n]{1,160}>|(?<![0-9])[-−－](?=\s*[0-9])|[0-9]+(?:[.,][0-9]+)*|[%％]",RegexOptions.CultureInvariant);
    internal static bool SameValues(string source,string translated)
    {
        static IEnumerable<string> Tokens(string value)=>DigitsAndTags.Matches(NormalizeFullWidthDigits(value))
            .Select(m=>m.Value switch { "％"=>"%", "−" or "－"=>"-", _=>m.Value });
        // In approved expressions "50% × lost HP [%]" is written "잃은 체력[%] × 50%".
        // A bracketed unit may move, but its count and all ordered numerical values must match.
        source=source.Replace('％','%'); translated=translated.Replace('％','%');
        if (source.Split("[%]").Length!=translated.Split("[%]").Length) return false;
        return Tokens(source.Replace("[%]","")).SequenceEqual(Tokens(translated.Replace("[%]","")));
    }

    internal static bool ResolveDisplay(string source,Slot slot,out string ko,out long edition)
    {
        lock(Gate) {
            ko=null;
            edition=_edition;
            if (OriginalUi || !Config.EnableUiTranslation || string.IsNullOrEmpty(source) ||
                slot.Field==Field.Numeric || source.Contains('{') || source.Contains('}')) return false;
            bool scoped=slot.Field!=Field.Unknown;
            if (slot.Field==Field.Banner && source.Length<=60) {
                var m=Badge.Match(NormalizeFullWidthDigits(source));
                if (m.Success) {
                    string unit=m.Groups["unit"].Value switch {"時間"=>"시간","分"=>"분","秒"=>"초",_=>"일"};
                    ko=m.Groups["open"].Value+m.Groups["days"].Value+unit+(m.Groups["open"].Success?"</color>":"");
                    return true;
                }
            }
            if (source.Length<=24 && slot.Field is Field.RateNote or Field.Unknown) {
                var step=LastPull.Match(NormalizeFullWidthDigits(source));
                if(step.Success) { ko=step.Groups[1].Value+"회("+step.Groups[2].Value+"번째)";return true; }
            }
            if (source.Length<=60 && (slot.Field is Field.Date or Field.Banner or Field.Unknown)) {
                var m=EndTime.Match(source);
                if(m.Success) { ko=m.Groups["when"].Value+"까지";return true; }
            }
            if (Config.EnableApiTranslation && PresentationAreas!=Area.None) {
                string key=source.Contains('\r') ? source.Replace("\r\n","\n") : source;
                // The list position changes when campaigns rotate. Only the title belongs to the API.
                if (slot.Area==Area.Gacha && slot.Field==Field.Title && key[0]=='[' &&
                    key.IndexOf(']') is int end && end is >=2 and <=6 && end+1<key.Length &&
                    key.AsSpan(1,end-1).IndexOfAnyExceptInRange('0','9')<0) {
                    var title=key[(end+1)..];
                    var translated=displayCatalog.Find(title,new Slot(Area.Gacha,Field.Title,
                        "gacha_canvas.gacha_list[*].name"),out bool conflict);
                    if(!conflict && translated!=null && SameValues(title,translated)) {
                        ko=key[..(end+1)]+translated;
                        return true;
                    }
                }
                if (!scoped && _ui.TryGetValue(source,out ko)) return ko!=source;
                ko=displayCatalog.Find(key,slot,out bool ambiguous);
                if (ambiguous) return false;
                if (ko!=null) return slot.Field is not (Field.Banner or Field.Date or Field.EffectBody or Field.RateNote)
                    || SameValues(source,ko);
            }
            if (!scoped && ApiLabel(source.Replace("\r\n","\n"),out ko)) return true;
            if (!TryTranslateUiCurrent(source,out ko) || string.IsNullOrEmpty(ko) || ko==source) return false;
            return !scoped || SameValues(source,ko);
        }
    }
}
