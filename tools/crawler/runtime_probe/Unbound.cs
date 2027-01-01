using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LilyMod;

public static partial class LilytransStore
{
    // Possible outputs only. test_probe.py checks this list against UiTextPatch.
    // A live owner also requires a matching ancestor on the actual screen.
    private static readonly HashSet<string> Owners = new() {
        "/exchange_index", "/loginpass_index", "/event_quest_main_index", "/character_index",
        "/gacha_trade", "/harvest", "/mission_index/weekly", "/mission_index/category",
        "/gacha_index", "/mission_index", "/shop_index", "/present_index",
        "/tower_quest_main_index", "/plant_index", "/random_box_content"
    };

    private static string PossibleOwner(string ep,string path) {
        if (!Owners.Contains(ep)) return null;
        if (ep=="/mission_index") {
            if (path.StartsWith("weekly_list[")) return ep+"/weekly";
            if (path.StartsWith("mission_category_list[")) return ep+"/category";
        }
        return ep;
    }

    // Run last in the disposable probe. Populate all label conflicts before
    // testing the generic UI and an explicitly simulated owner separately.
    private static object AuditUnbound(string output, List<(Key key, string expected)> rows,
                                       Dictionary<Key,SortedSet<int>> evidence)
    {
        static string Endpoint(Key k) => k.Endpoint == "*"
            ? k.Path.StartsWith("quest_detail_canvas.",StringComparison.Ordinal) ? "/quest_detail" : null
            : k.Endpoint;
        static bool Supported(Key k) => Endpoint(k) is string ep && Regex.IsMatch(ep,@"^/[a-zA-Z0-9_]+$") &&
            k.Path.Length <= 512 && Regex.IsMatch(k.Path,@"^[\w-]+(?:\[\*\]|\.[\w-]+)*$") &&
            k.Path.Count(c=>c is '[' or '.') < 50 && !PresentationRules.PersonalPath(k.Path);
        static string Compare(string source,string actual,string expected) =>
            string.IsNullOrWhiteSpace(actual) || actual==source ? "missing" :
            !CompleteUi(source,actual) ? "partial" : actual==expected ? "match" : "different";
        var api = new Dictionary<Key,string>();
        foreach (var (key, expected) in rows) {
            if (!Supported(key)) continue;
            JsonNode node=JsonValue.Create(key.Source);
            foreach (var part in key.Path.Replace("[*]",".*").Split('.').Reverse())
                node=part=="*" ? new JsonArray(node) : new JsonObject { [part]=node };
            string ep=Endpoint(key), body=node.ToJsonString();
            // TranslateApiJson is a diagnostic control only. The mod keeps
            // the original response and observes labels via PrepareDisplayJson.
            var leaf=JsonNode.Parse(TranslateApiJson(ep,body));
            while (leaf is JsonObject or JsonArray)
                leaf=leaf is JsonObject obj ? obj.Single().Value : leaf[0];
            api[key]=Compare(key.Source,leaf?.GetValue<string>(),expected);
            PrepareDisplayJson(ep,body);
        }
        using var file=new StreamWriter(output);
        var totals=new SortedDictionary<string,int>();
        int observed=0;
        foreach (var (k,expected) in rows) {
            string ep=Endpoint(k),src=k.Source;
            bool seen=ep!=null && evidence.ContainsKey(new Key(ep,k.Path,src));
            if(seen)observed++;
            string control=api.GetValueOrDefault(k,"unsupported");
            string generic="unsupported", scoped="unsupported", state="unsupported";
            bool context=false;
            string owner=PossibleOwner(ep,k.Path);
            if(control!="unsupported") {
                generic=Compare(src,ResolveDisplay(src,default,out string value,out _) ? value : null,expected);
                context=ContextLabel(src,owner,id=>id,out string local);
                scoped=context ? Compare(src,local,expected) : generic;
                state=scoped!="match" ? scoped : generic!="match" ? "owner_required" :
                      control!="match" ? "fallback_only" : "match";
            }
            totals[state]=totals.GetValueOrDefault(state)+1;
            file.WriteLine(JsonSerializer.Serialize(new {
                endpoint=k.Endpoint, simulated_endpoint=ep, path=k.Path, source_sha256=Digest(src),
                observed=seen, api=control, generic, owner, scoped, context, state
            }));
        }
        return new { total=rows.Count, observed, states=totals };
    }
}
