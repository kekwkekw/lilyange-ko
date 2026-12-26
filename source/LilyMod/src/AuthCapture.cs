using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace LilyMod
{
    /// <summary>
    /// In-app sanitized API capture supporting both:
    /// - "broad": captures ALL non-auth endpoints on lilyange.saikyo.biz, stripping PII/session/token keys
    ///   while preserving complete response schemas, Japanese text, IDs, and static asset URLs (schema v3-broad).
    /// - "strict": captures only the 7 policy-reviewed endpoints projected through CaptureContract (schema v2).
    /// </summary>
    public static class AuthCapture
    {
        public const string CaptureSchemaStrict = "lilyange-auth-capture-v2";
        public const string CaptureSchemaBroad = "lilyange-auth-capture-v3-broad";
        public const string SourceTier = "official_authenticated_sanitized";
        public const string CaptureSource = "lilymod_android_v0.5.4";
        public static string CaptureDir => Path.Combine(LilytransStore.RootDir, "auth_capture_v2");
        private static readonly object WriteLock = new object();

        // Auth/PII/credential keys are ALWAYS stripped even in broad mode.
        private static readonly HashSet<string> ForbiddenExactKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "user_id", "viewer_id", "dmm_id", "player_id", "account_id", "member_id",
            "uid", "uuid", "sid", "session_id", "session_key", "token", "access_token",
            "refresh_token", "auth_token", "csrf_token", "cookie", "device_id", "device_token",
            "imei", "idfv", "gaid", "email", "mail", "password", "secret", "hash_key",
            "friend_code", "invite_code", "transfer_code", "serial_code", "receipt",
            "signature", "ip", "ip_address", "dmm_viewer_id", "dmm_onetime_token",
            "auth_key", "session_token", "login_token"
        };

        private static readonly string[] ForbiddenKeySubstrings =
        {
            "token", "session", "password", "secret", "cookie", "viewer_id", "dmm_id",
            "device_id", "friend_code", "transfer_code", "receipt", "email", "auth_key",
            "user_id", "player_id", "account_id", "member_id", "owner_id", "uuid", "ip_address",
            "signature", "nickname", "user_name", "player_name", "profile_message", "user_comment"
        };

        private static readonly HashSet<string> ForbiddenSelectorKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "user_id", "viewer_id", "dmm_id", "player_id", "account_id", "sid", "session",
            "session_id", "token", "access_token", "auth_token", "cookie", "device_id",
            "sign", "signature", "hash", "password", "secret", "os"
        };

        public static bool IsBroadMode()
        {
            return string.Equals(LilytransStore.Config?.CaptureMode, "broad", StringComparison.OrdinalIgnoreCase);
        }

        public static bool ShouldCapture(string endpoint)
        {
            if (LilytransStore.Config?.EnableAuthCapture != true || LilytransStore.Config.CaptureUntilUtc<=DateTime.UtcNow || string.IsNullOrEmpty(endpoint))
                return false;
            if (IsBlockedEndpoint(endpoint)) return false;
            if (IsBroadMode())
                return true;
            return CaptureContract.Supports(endpoint);
        }

        public static bool IsBlockedEndpoint(string ep)
        {
            if (string.IsNullOrEmpty(ep)) return true;
            return ep.Contains("character_data", StringComparison.OrdinalIgnoreCase)
                || ep.Contains("VerifyCharData", StringComparison.OrdinalIgnoreCase)
                || ep.Contains("create_session", StringComparison.OrdinalIgnoreCase)
                || (ep.Contains("login", StringComparison.OrdinalIgnoreCase) && !ep.Contains("loginpass", StringComparison.OrdinalIgnoreCase));
        }

        public static bool IsGameRequest(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme != "file")
                return uri.Scheme == "https" && uri.Host == "lilyange.saikyo.biz" && uri.IsDefaultPort && uri.UserInfo.Length == 0;
            return !url.StartsWith("//") && !url.Contains(":") && !url.Contains('\\');
        }

        public static Dictionary<string, string> ReadSelectors(string url, Il2CppSystem.Collections.Generic.Dictionary<string, string> param)
        {
            bool broad = IsBroadMode();
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                foreach (var part in uri.Query.TrimStart('?').Split('&'))
                {
                    if (string.IsNullOrEmpty(part)) continue;
                    var pair = part.Split('=', 2);
                    if (pair.Length != 2) continue;
                    string k = Uri.UnescapeDataString(pair[0]).Trim();
                    string v = Uri.UnescapeDataString(pair[1]).Trim();
                    TryAddSelector(values, k, v, broad);
                }
            }
            if (param != null)
            {
                if (broad)
                {
                    foreach (var kv in param)
                        TryAddSelector(values, kv.Key, kv.Value, true);
                }
                else
                {
                    foreach (var key in CaptureContract.SelectorKeys)
                        if (param.TryGetValue(key, out var value))
                            TryAddSelector(values, key, value, false);
                }
            }
            return values;
        }

        private static void TryAddSelector(Dictionary<string, string> values, string key, string value, bool broad)
        {
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(value)) return;
            if (!broad)
            {
                if (!CaptureContract.SelectorKeys.Contains(key)) return;
                if (value.Length > 12 || value.Any(c => c < '0' || c > '9'))
                    throw new InvalidDataException("Invalid capture selector");
                if (values.TryGetValue(key, out var old) && old != value)
                    throw new InvalidDataException("Conflicting capture selector");
                values[key] = value;
                return;
            }

            if (ForbiddenSelectorKeys.Contains(key) || IsForbiddenKey(key)) return;
            if (key.Length > 48 || value.Length > 64) return;
            if (!key.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '-')) return;
            if (!value.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.')) return;
            values[key] = value;
        }

        public static void RecordRawResponseAsync(string endpoint, string rawJson, Dictionary<string, string> selectors)
        {
            if (!ShouldCapture(endpoint) || string.IsNullOrEmpty(rawJson)) return;
            bool broad = IsBroadMode();
            var selected = new Dictionary<string, string>(selectors ?? new Dictionary<string, string>());
            Task.Run(() =>
            {
                try { ProcessAndWrite(endpoint, rawJson, selected, broad); }
                catch (Exception ex) { LilyModCore.Log?.Warning($"[LILY-CAPTURE] Rejected {endpoint}: {ex.GetType().Name}: {ex.Message}"); }
            });
        }

        private static void ProcessAndWrite(string ep, string raw, Dictionary<string, string> selected, bool broad)
        {
            if (Encoding.UTF8.GetByteCount(raw) > 64 * 1024 * 1024)
                throw new InvalidDataException("Response too large");

            JsonNode parsed;
            string responseFormat = "json";
            try { parsed = JsonNode.Parse(raw); }
            catch (JsonException) when (broad && !raw.TrimStart().StartsWith("{") && !raw.TrimStart().StartsWith("["))
            {
                parsed = JsonValue.Create(raw);
                responseFormat = raw.TrimStart().StartsWith("<") ? "html" : "text";
            }
            if (parsed == null) return;

            JsonNode payload;
            string schema;
            int strippedKeys = 0;

            if (!broad)
            {
                payload = CaptureContract.Project(ep, parsed);
                schema = CaptureSchemaStrict;
            }
            else
            {
                payload = SanitizeBroadNode(parsed, ref strippedKeys);
                schema = CaptureSchemaBroad;
            }

            var selectors = new JsonObject();
            foreach (var k in selected.Keys.OrderBy(k => k, StringComparer.Ordinal))
                selectors[k] = selected[k];

            string hash = LilytransStore.Sha256Hex(payload.ToJsonString());
            string selectorHash = LilytransStore.Sha256Hex(selectors.ToJsonString());
            string safeEp = ep.TrimStart('/').Replace('/', '_');
            if (string.IsNullOrEmpty(safeEp)) safeEp = "root";
            string fileName = safeEp + "__" + selectorHash + "__" + hash + ".sanitized.json";

            var doc = new JsonObject
            {
                ["schema"] = schema,
                ["source_tier"] = SourceTier,
                ["capture_source"] = CaptureSource,
                ["policy_sha256"] = CaptureContract.PolicyHash,
                ["endpoint"] = ep,
                ["selectors"] = selectors,
                ["captured_at_utc"] = DateTime.UtcNow.ToString("o"),
                ["sanitized_sha256"] = hash,
                ["payload"] = payload
            };
            if (broad)
            {
                doc["capture_mode"] = "broad";
                doc["response_format"] = responseFormat;
                doc["stripped_pii_keys"] = strippedKeys;
            }

            lock (WriteLock)
            {
                Directory.CreateDirectory(CaptureDir);
                string path = Path.Combine(CaptureDir, fileName);
                if (!File.Exists(path)) {
                    var data=Encoding.UTF8.GetBytes(doc.ToJsonString());
                    if(DateTime.UtcNow>=LilytransStore.Config.CaptureUntilUtc ||
                        new DirectoryInfo(CaptureDir).EnumerateFiles().Sum(f=>f.Length)+data.Length>128L*1024*1024)return;
                    LilytransStore.AtomicWriteBytes(path,data);
                }
                byte[] bytes = File.ReadAllBytes(path);
                string manifestPath = Path.Combine(CaptureDir, "capture_manifest.json");
                JsonObject manifest = File.Exists(manifestPath) ? JsonNode.Parse(File.ReadAllText(manifestPath)) as JsonObject : null;
                manifest ??= new JsonObject { ["schema"] = CaptureSchemaBroad + "-manifest", ["files"] = new JsonObject() };
                var files = (JsonObject)manifest["files"];
                files[fileName] = new JsonObject
                {
                    ["endpoint"] = ep,
                    ["schema"] = schema,
                    ["sha256"] = CaptureContract.Hash(bytes),
                    ["bytes"] = bytes.Length,
                    ["sanitized_sha256"] = hash
                };
                manifest["policy_sha256"] = CaptureContract.PolicyHash;
                manifest["total_files"] = files.Count;
                LilytransStore.AtomicWriteBytes(manifestPath, Encoding.UTF8.GetBytes(manifest.ToJsonString()));
            }
            LilyModCore.Log?.Msg($"[LILY-CAPTURE] Saved {(broad ? "broad" : "strict")} {ep} ({hash.Substring(0, 12)}, stripped={strippedKeys})");
        }

        private static bool IsForbiddenKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            if (ForbiddenExactKeys.Contains(key)) return true;
            string low = key.ToLowerInvariant();
            for (int i = 0; i < ForbiddenKeySubstrings.Length; i++)
            {
                if (low.IndexOf(ForbiddenKeySubstrings[i], StringComparison.Ordinal) >= 0)
                    return true;
            }
            return false;
        }

        private static JsonNode SanitizeBroadNode(JsonNode node, ref int strippedKeys, string path = "")
        {
            if (node == null) return null;
            if (node is JsonObject obj)
            {
                var clean = new JsonObject();
                foreach (var kv in obj)
                {
                    string childPath = path.Length == 0 ? kv.Key : path + "." + kv.Key;
                    if (IsForbiddenKey(kv.Key) || PresentationRules.PersonalPath(childPath))
                    {
                        strippedKeys++;
                        continue;
                    }
                    clean[kv.Key] = SanitizeBroadNode(kv.Value, ref strippedKeys, childPath);
                }
                return clean;
            }
            if (node is JsonArray arr)
            {
                var cleanArr = new JsonArray();
                for (int i = 0; i < arr.Count; i++)
                    cleanArr.Add(SanitizeBroadNode(arr[i], ref strippedKeys, path + "[*]"));
                return cleanArr;
            }
            if (node is JsonValue jv)
            {
                if (jv.TryGetValue(out string s) && !string.IsNullOrEmpty(s))
                {
                    s = Regex.Replace(s,
                        @"\b(?:opensocial_viewer_id|session_id|access_token|auth_token)[""']?\s*[:=]\s*(?:""[^""]*""|'[^']*'|[^\s&<>""',;]+)",
                        "[redacted]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                    // Include embedded HTML/CSS URLs; strip fragments as well as queries.
                    return JsonValue.Create(Regex.Replace(s, @"(?:https?://|(?<![\w/])/?img/)[^\s<>""']+", match =>
                    {
                        string value = System.Net.WebUtility.HtmlDecode(match.Value);
                        if (value.StartsWith("/img/") || value.StartsWith("img/"))
                            return value.Split('?', '#')[0];
                        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.UserInfo.Length == 0)
                            return uri.GetLeftPart(UriPartial.Path);
                        return "";
                    }, RegexOptions.IgnoreCase));
                }
                return jv.DeepClone();
            }
            return null;
        }
    }
}
