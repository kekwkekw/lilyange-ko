using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace LilyMod
{
    // Only fields in the embedded, reviewed contract leave the response callback.
    public static class AuthCapture
    {
        public const string CaptureSchema = "lilyange-auth-capture-v2";
        public const string SourceTier = "official_authenticated_sanitized";
        public const string CaptureSource = "lilymod_android_v0.5.1";
        public static string CaptureDir => Path.Combine(LilytransStore.RootDir, "auth_capture_v2");
        private static readonly object WriteLock = new object();
        public static bool ShouldCapture(string endpoint) =>
            LilytransStore.Config?.EnableAuthCapture == true && CaptureContract.Supports(endpoint);

        public static Dictionary<string,string> ReadSelectors(string url, Il2CppSystem.Collections.Generic.Dictionary<string,string> param)
        {
            var values = new Dictionary<string,string>(StringComparer.Ordinal);
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
                foreach (var part in uri.Query.TrimStart('?').Split('&'))
                {
                    var pair = part.Split('=', 2);
                    if (pair.Length == 2 && CaptureContract.SelectorKeys.Contains(pair[0]))
                        AddSelector(values, pair[0], Uri.UnescapeDataString(pair[1]));
                }
            if (param != null)
                foreach (var key in CaptureContract.SelectorKeys)
                    if (param.TryGetValue(key, out var value)) AddSelector(values, key, value);
            return values;
        }
        private static void AddSelector(Dictionary<string,string> values, string key, string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 12 || value.Any(c => c < '0' || c > '9'))
                throw new InvalidDataException("Invalid capture selector");
            if (values.TryGetValue(key, out var old) && old != value) throw new InvalidDataException("Conflicting capture selector");
            values[key] = value;
        }
        public static void RecordRawResponseAsync(string endpoint, string rawJson, Dictionary<string,string> selectors)
        {
            if (!ShouldCapture(endpoint) || string.IsNullOrEmpty(rawJson)) return;
            var selected = new Dictionary<string,string>(selectors ?? new Dictionary<string,string>());
            Task.Run(() => {
                try { ProcessAndWrite(endpoint, rawJson, selected); }
                catch (Exception ex) { LilyModCore.Log?.Warning($"[LILY-CAPTURE] Rejected {endpoint}: {ex.GetType().Name}"); }
            });
        }
        private static void ProcessAndWrite(string ep, string raw, Dictionary<string,string> selected)
        {
            if (Encoding.UTF8.GetByteCount(raw) > 64 * 1024 * 1024) throw new InvalidDataException("Response too large");
            var payload = CaptureContract.Project(ep, JsonNode.Parse(raw));
            var selectors = new JsonObject();
            foreach (var k in selected.Keys.OrderBy(k => k, StringComparer.Ordinal)) selectors[k] = selected[k];
            string hash = LilytransStore.Sha256Hex(payload.ToJsonString());
            string selectorHash = LilytransStore.Sha256Hex(selectors.ToJsonString());
            string fileName = ep.TrimStart('/') + "__" + selectorHash + "__" + hash + ".sanitized.json";
            var doc = new JsonObject {
                ["schema"] = CaptureSchema, ["source_tier"] = SourceTier, ["capture_source"] = CaptureSource,
                ["policy_sha256"] = CaptureContract.PolicyHash, ["endpoint"] = ep, ["selectors"] = selectors,
                ["captured_at_utc"] = DateTime.UtcNow.ToString("o"), ["sanitized_sha256"] = hash, ["payload"] = payload
            };
            lock (WriteLock)
            {
                Directory.CreateDirectory(CaptureDir);
                string path = Path.Combine(CaptureDir, fileName);
                // Immutable observations: retrying the same response never overwrites its first capture.
                if (!File.Exists(path)) LilytransStore.AtomicWriteBytes(path, Encoding.UTF8.GetBytes(doc.ToJsonString()));
                byte[] bytes = File.ReadAllBytes(path);
                string manifestPath = Path.Combine(CaptureDir, "capture_manifest.json");
                JsonObject manifest = File.Exists(manifestPath) ? JsonNode.Parse(File.ReadAllText(manifestPath)) as JsonObject : null;
                manifest ??= new JsonObject { ["schema"] = CaptureSchema + "-manifest", ["files"] = new JsonObject() };
                var files = (JsonObject)manifest["files"];
                files[fileName] = new JsonObject { ["endpoint"] = ep, ["sha256"] = CaptureContract.Hash(bytes), ["bytes"] = bytes.Length, ["sanitized_sha256"] = hash };
                manifest["policy_sha256"] = CaptureContract.PolicyHash;
                manifest["total_files"] = files.Count;
                LilytransStore.AtomicWriteBytes(manifestPath, Encoding.UTF8.GetBytes(manifest.ToJsonString()));
            }
            LilyModCore.Log?.Msg($"[LILY-CAPTURE] Saved v2 {ep} ({hash.Substring(0,12)})");
        }
    }
}
