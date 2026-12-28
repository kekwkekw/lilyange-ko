using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LilyMod;

public static partial class LilytransStore
{
    private static bool ResidualJapanese(string text) =>
        Regex.IsMatch(text, @"[ぁ-ゖァ-ヺ一-鿿々ｦ-ﾝ]");

    internal static bool CompleteUi(string source, string value) =>
        !string.IsNullOrWhiteSpace(value) && source != value && !ResidualJapanese(value);

    // Partial UI substitution (e.g. only a date) is not evidence about the API.
    // Replay one non-personal leaf at its own path without persisting payload text.
    internal static void PartialRoutes(string obs, string output, Dictionary<string,string> ui)
    {
        using var file = new StreamWriter(output);
        var seen = new HashSet<Key>();
        foreach (var line in File.ReadLines(obs))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var row = doc.RootElement;
            if (!row.TryGetProperty("source_jp",out var jp) || !row.TryGetProperty("endpoint",out var ep)
                || !row.TryGetProperty("path_pattern",out var field)) continue;
            string src = jp.GetString(), path = field.GetString(), endpoint = ep.GetString();
            if (string.IsNullOrEmpty(src) || !ui.TryGetValue(src,out var ko) || !ResidualJapanese(ko)
                || string.IsNullOrEmpty(path) || PresentationRules.PersonalPath(path)
                || !Regex.IsMatch(endpoint ?? "", @"^/[a-zA-Z0-9_]+$")
                || !seen.Add(new Key(endpoint,path,src))) continue;

            string state = "unsupported_path";
            if (path.Length <= 512 && Regex.IsMatch(path, @"^[\w-]+(?:\[\*\]|\.[\w-]+)*$")
                && path.Count(c => c == '[' || c == '.') < 50)
            {
                JsonNode tree = JsonValue.Create(src);
                foreach (var segment in path.Replace("[*]",".*").Split('.').Reverse())
                    tree = segment == "*" ? new JsonArray(tree) : new JsonObject { [segment] = tree };
                var result = JsonNode.Parse(TranslateApiJson(endpoint,tree.ToJsonString()));
                while (result is JsonObject or JsonArray)
                    result = result is JsonObject obj ? obj.Single().Value : result[0];
                string value = result?.GetValue<string>();
                state = string.IsNullOrWhiteSpace(value) ? "missing" : value == src ? "original_api"
                      : CompleteUi(src, value) ? "resolved_api" : "mixed_api";
            }
            file.WriteLine(JsonSerializer.Serialize(new {endpoint,path,source_sha256=Digest(src),state}));
        }
    }
}
