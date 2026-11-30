using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LilyMod
{
    // Pure .NET projection is also executed against real responses by the desktop harness.
    public static class CaptureContract
    {
        private static readonly byte[] PolicyBytes = LoadPolicy();
        private static readonly JsonObject Policy = (JsonObject)JsonNode.Parse(PolicyBytes);
        public static readonly string PolicyHash = Hash(PolicyBytes);
        public static readonly HashSet<string> SelectorKeys = new HashSet<string>(Policy["selectors"].AsArray().Select(x=>x.GetValue<string>()));
        private static byte[] LoadPolicy()
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("LilyMod.capture_policy.json");
            using var ms = new MemoryStream();
            if (stream == null) throw new InvalidDataException("Capture policy missing");
            stream.CopyTo(ms); return ms.ToArray();
        }
        public static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        public static bool Supports(string endpoint) => endpoint != null && Policy["endpoints"].AsObject().ContainsKey(endpoint);
        public static JsonObject Project(string endpoint, JsonNode source)
        {
            if (!Supports(endpoint) || source is not JsonObject) throw new InvalidDataException("Unreviewed response");
            var result = (JsonObject)Select(source, Policy["endpoints"][endpoint].AsObject());
            if (result.Count == 0) throw new InvalidDataException("No approved response root");
            foreach (var key in new[] {"characters_book", "equipment_book"})
                if (result.TryGetPropertyValue(key, out var rows))
                {
                    if (rows is not JsonArray array) throw new InvalidDataException("Invalid book array");
                    var ids = new HashSet<int>();
                    foreach (var row in array)
                        if (row is not JsonObject obj || obj["id"] == null || !ids.Add(obj["id"].GetValue<int>()))
                            throw new InvalidDataException("Invalid book identity");
                }
            return result;
        }
        private static JsonNode Select(JsonNode node, JsonObject spec)
        {
            if (node == null) return null;
            if (spec["properties"] is JsonObject props)
            {
                if (node is not JsonObject obj) throw new InvalidDataException("Expected object");
                var clean = new JsonObject();
                foreach (var kv in obj)
                    if (props[kv.Key] is JsonObject childSpec) clean[kv.Key] = Select(kv.Value, childSpec);
                return clean;
            }
            if (spec["elements"] is JsonObject itemSpec)
            {
                if (node is JsonArray array)
                {
                    var clean = new JsonArray();
                    foreach (var item in array) clean.Add(Select(item,itemSpec));
                    return clean;
                }
                if (node is JsonObject obj)
                {
                    var clean = new JsonObject();
                    foreach (var kv in obj)
                    {
                        if (kv.Key.Length == 0 || kv.Key.Length > 12 || kv.Key.Any(c=>c<'0'||c>'9')) throw new InvalidDataException("Invalid numeric map key");
                        clean[kv.Key] = Select(kv.Value,itemSpec);
                    }
                    return clean;
                }
                throw new InvalidDataException("Expected collection");
            }
            var type = spec["type"].GetValue<string>();
            if (type == "number")
            {
                if (node.GetValueKind() != JsonValueKind.Number || !double.IsFinite(node.GetValue<double>())) throw new InvalidDataException("Expected number");
                return node.DeepClone();
            }
            if (node.GetValueKind() != JsonValueKind.String) throw new InvalidDataException("Expected string");
            string value = node.GetValue<string>();
            if (value.Length > 200000) throw new InvalidDataException("Oversized string");
            return JsonValue.Create(type == "url" ? CleanUrl(value) : value);
        }
        private static string CleanUrl(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            if (value.StartsWith("/img/") || value.StartsWith("img/")) value = "https://lilyange.webaccel.saikyo.biz/" + value.TrimStart('/');
            if (value.Any(char.IsWhiteSpace) || value.Contains('\\') || value.Contains("..")) return "";
            if (!Uri.TryCreate(value,UriKind.Absolute,out var uri) || uri.Scheme != "https" || uri.UserInfo.Length > 0 || uri.Port != 443) return "";
            if (Policy["static_hosts"][uri.Host] is not JsonArray prefixes || !prefixes.Any(x=>uri.AbsolutePath.StartsWith(x.GetValue<string>(),StringComparison.Ordinal))) return "";
            return "https://" + uri.Host + uri.AbsolutePath;
        }
    }
}
