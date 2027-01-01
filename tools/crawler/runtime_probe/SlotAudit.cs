using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LilyMod;

// Compiled only into the offline crawler. A dictionary match does not imply that
// the live UI slot will accept it. Keep all simulated observations process-local.
public static partial class LilytransStore
{
    private readonly record struct Key(string Endpoint, string Path, string Source);
    private static string Digest(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    // Only record evidence for known fields. The audit file never stores text,
    // observed values, account metadata, or raw responses.
    private static Dictionary<Key, SortedSet<int>> ReadEvidence(string path)
    {
        var result = new Dictionary<Key, SortedSet<int>>();
        if (path == null) return result;
        foreach (var line in File.ReadLines(path)) {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var doc = JsonDocument.Parse(line);
            var row = doc.RootElement;
            if (!row.TryGetProperty("endpoint", out var ep) || !row.TryGetProperty("path_pattern", out var field))
                continue;
            var key = new Key(ep.GetString(), field.GetString(), row.GetProperty("source_jp").GetString());
            if (PresentationRules.PersonalPath(key.Path) ||
                !(_apiDict.TryGetValue(key.Endpoint, out var fields) && fields.ContainsKey(key.Path) ||
                  _apiDict.TryGetValue("*", out var shared) && shared.ContainsKey(key.Path))) continue;
            if (!result.TryGetValue(key, out var ids)) result[key] = ids = new();
            if (row.TryGetProperty("equipment_id", out var id) && id.ValueKind == JsonValueKind.Number &&
                id.TryGetInt32(out int equipment) && equipment > 0) ids.Add(equipment);
        }
        return result;
    }

    // Nested equipment in exchange/reward dialogs is passed to EquipmentPopupWindowContent
    // with a GearBody/GearName binding, even though Classify() returns no API display slot.
    // Send one synthetic public dictionary entry through the real observation path.
    private static void ObserveGear(string endpoint, string path, string source)
    {
        JsonNode payload = JsonValue.Create(source);
        foreach (string segment in path.Split('.').Reverse()) {
            string key = segment;
            while (key.EndsWith("[*]",StringComparison.Ordinal) || key.EndsWith("[]",StringComparison.Ordinal)) {
                payload = new JsonArray(payload);
                key = key[..key.LastIndexOf('[')];
            }
            payload = new JsonObject { [key] = payload };
        }
        PrepareDisplayJson(endpoint, payload.ToJsonString());
    }

    internal static void AuditSlots(string output, string observations, string routes)
    {
        PresentationAreas = Area.Gacha | Area.Profile | Area.Rates | Area.Book |
                            Area.Character | Area.Skill | Area.Equipment;
        var evidence = ReadEvidence(observations);
        var pending = new List<(Key key, string expected)>();
        void Unbound(string endpoint, string path, Dictionary<string,string> table) {
            if (routes == null) return;
            foreach (var pair in table.OrderBy(p => p.Key, StringComparer.Ordinal))
                pending.Add((new Key(endpoint,path,pair.Key),pair.Value));
        }
        var issues = new List<object>();
        var failures = new HashSet<string>();
        var byField = new SortedDictionary<string,int>(StringComparer.Ordinal);
        int checks = 0, observed = 0, gear = 0, unbound = 0, differed = 0;
        foreach (var (endpoint, fields) in _apiDict.OrderBy(x => x.Key, StringComparer.Ordinal)) {
            foreach (var (path, table) in fields.OrderBy(x => x.Key, StringComparer.Ordinal)) {
                if (PresentationRules.PersonalPath(path)) continue;
                var slot = DisplayCatalog.Classify(endpoint,path);
                bool external = slot == default;
                if (external) {
                    if (path.EndsWith(".equipment.description",StringComparison.Ordinal))
                        slot = new Slot(Area.Equipment,Field.GearBody);
                    else if (path.EndsWith(".equipment.name",StringComparison.Ordinal))
                        slot = new Slot(Area.Equipment,Field.GearName);
                    else { unbound += table.Count; Unbound(endpoint,path,table); continue; }
                }
                // FieldHooks.Gear uses a pathless slot, including in the book.
                if (slot.Field is Field.GearBody or Field.GearName) slot = new Slot(Area.Equipment,slot.Field);
                // Use a concrete endpoint only for the known wildcard quest detail schema.
                if (endpoint == "*" && !path.StartsWith("quest_detail_canvas.", StringComparison.Ordinal)) {
                    unbound += table.Count;
                    Unbound(endpoint,path,table);
                    continue;
                }
                string ep = endpoint == "*" ? "/quest_detail" : endpoint;
                foreach (var (source, approved) in table.OrderBy(x => x.Key, StringComparer.Ordinal)) {
                    if (string.IsNullOrWhiteSpace(source) || string.IsNullOrEmpty(approved) || approved == source)
                        continue;
                    if (external) ObserveGear(ep,path,source);
                    checks++;
                    if (slot.Field == Field.GearBody) gear++;
                    var label = slot.Field.ToString();
                    byField[label] = byField.GetValueOrDefault(label) + 1;
                    var key = new Key(ep,path,source);
                    bool seen = evidence.TryGetValue(key,out var ids);
                    if (seen) observed++;
                    bool matched = ResolveDisplay(source,slot,out var value,out _) &&
                        CompleteUi(source, value);
                    if (matched && value == approved) continue;
                    if (matched) differed++;
                    var digest = Digest(source);
                    bool ui = TryTranslateUi(source, out var fallback) && CompleteUi(source, fallback);
                    bool same = SameValues(source,approved);
                    string reason = matched ? "different_display_value"
                        : source.Contains('{') || source.Contains('}') ? "unformatted_placeholder"
                        : !same && value == approved ?
                            "value_guard" : "slot_unresolved";
                    if (!matched) failures.Add(digest);
                    issues.Add(new {
                        endpoint, path, source_sha256 = digest, slot = label, reason, observed = seen,
                        equipment_ids = ids?.ToArray() ?? Array.Empty<int>(),
                        ui_lookup = ui, same_values = same, display_accepted = matched
                    });
                }
            }
        }
        var replay = routes == null ? null : AuditUnbound(routes,pending,evidence);
        var result = new {
            schema = "lily-slot-audit-v1",
            scope = "CDN scoped fields and nested equipment, offline display resolver only",
            summary = new {
                @checked = checks, observed_pairs = observed, gear_body = gear, unbound_pairs = unbound,
                rejected = issues.Count - differed, unique_rejected = failures.Count,
                different = differed, by_field = byField
            },
            issues, replay
        };
        File.WriteAllText(output, JsonSerializer.Serialize(result,new JsonSerializerOptions { WriteIndented = true }));
    }
}
