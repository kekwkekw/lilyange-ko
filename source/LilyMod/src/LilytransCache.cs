using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MelonLoader;
using MelonLoader.Utils;

namespace LilyMod
{
    public class LilyModConfig
    {
        public const string DefaultCdnBaseUrl = "https://raw.githubusercontent.com/kekwkekw/lilyange-ko/main";
        public string CdnBaseUrl { get; set; } = DefaultCdnBaseUrl;
        public bool AllowCustomCdnUrl { get; set; } = false;
        public bool EnableDebugLog { get; set; } = false;
        public bool UseLocalCdn { get; set; } = false;
        public bool EnableApiTranslation { get; set; } = true;
        public string DisplayLanguage { get; set; } = "ko";
        public string LegacyFontMode { get; set; } = "auto";
        public bool EnableUiTranslation { get; set; } = true;
        public bool EnableScenarioTranslation { get; set; } = true;
        public bool EnableImageTranslation { get; set; } = true;
        public bool EnableAuthCapture { get; set; } = false;
        public DateTime CaptureUntilUtc { get; set; }
        public DateTime GachaCaptureUntilUtc { get; set; }
        public string CaptureMode { get; set; } = "strict";          // "broad" (all non-auth endpoints, PII-stripped) or "strict" (7-endpoint policy)
        public int MaxDebugLogs { get; set; } = 200;
        public int TargetFrameRate { get; set; } = 0;

        // Network stability (Addressables AssetBundle timeout/retry/concurrency)
        public bool EnableNetworkStabilityPatch { get; set; } = true;
        public int AssetBundleTimeoutSeconds { get; set; } = 30;
        public int AssetBundleRetryCount { get; set; } = 3;
        public int MaxConcurrentWebRequests { get; set; } = 8;

        // Dialogue window opacity & transparent text readability enhancement (GCMod parity)
        public float DialogueWindowAlpha { get; set; } = -1f;       // -1 = follow in-game WindowAlpha slider; 0..1 = override
        public float DialogueAuthorNameAlpha { get; set; } = -1f;   // -1 = follow window alpha; 0..1 = override
        public bool EnableTextReadability { get; set; } = true;
        public float ReadabilityAlphaThreshold { get; set; } = 0.85f; // auto-apply when window alpha <= threshold (1.0 = always)
        public string MessageTextColorHex { get; set; } = "FFFFFFFF";
        public string NameTextColorHex { get; set; } = "FFFFFFFF";
        public string OutlineColorHex { get; set; } = "242424EB";
        public float OutlineDistance { get; set; } = 2.0f;
        public float FaceDilate { get; set; } = 0.3f;
        public float OutlineWidth { get; set; } = 0.3f;
        public float OutlineSoftness { get; set; } = 0.01f;
    }

    public class ScenarioFragment
    {
        public string LineHash;
        public int Mode;
        public string GuardSha256;
        public string TextKo;
    }

    public class ApiTemplateRule
    {
        public string Id;
        public string Endpoint;
        public string Method;
        public string[] Paths;
        public string SourceRegex;
        public string KoFormat;
        public Regex CompiledRegex;
        public int[] TranslateCaptures = Array.Empty<int>();
    }

    public static partial class LilytransStore
    {
        public static MelonLogger.Instance Log;
        public static LilyModConfig Config = new LilyModConfig();
        public static string RootDir => Path.Combine(MelonEnvironment.UserDataDirectory, "LilyMod");
        public static string LocalCdnDir => Path.Combine(RootDir, "cdn");
        public static string CacheDir => Path.Combine(RootDir, "cache");
        public static volatile bool CoreReady;
        public static volatile bool PendingFontReload;
        public static volatile bool PendingImageReload;

        public static long Hits;
        public static long Misses;
        public static long GuardMismatches;

        public static string FontFilePath
        {
            get
            {
                string local = Path.Combine(LocalCdnDir, "fonts", "NotoSansKR-Regular.ttf");
                if (CoreRoot==LocalCdnDir && File.Exists(local)) return local;
                string cached = Path.Combine(CoreRoot ?? CacheDir, "fonts", "NotoSansKR-Regular.ttf");
                if (File.Exists(cached)) return cached;
                return Path.Combine(CacheDir,"fonts","NotoSansKR-Regular.ttf");
            }
        }

        private static readonly CancellationTokenSource SyncLifetime = new CancellationTokenSource();
        private static int _syncRunning;
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        private static readonly string[] CoreFiles =
        {
            "translations/ko/ui.json",
            "translations/ko/names.json",
            "translations/ko/api_dict.json",
            "translations/ko/api_templates.json",
            "translations/ko/scenario_index.json",
            "fonts/NotoSansKR-Regular.ttf"
        };

        private static volatile Dictionary<string, string> _ui = new Dictionary<string, string>(StringComparer.Ordinal);
        private static volatile Dictionary<string, string> _names = new Dictionary<string, string>(StringComparer.Ordinal);
        private static volatile Dictionary<string, string> _scenarioIndex = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static volatile Dictionary<string, string> _scenarioSha = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static volatile Dictionary<string, Dictionary<string, Dictionary<string, string>>> _apiDict =
            new Dictionary<string, Dictionary<string, Dictionary<string, string>>>(StringComparer.OrdinalIgnoreCase);
        private static volatile Dictionary<string, List<ApiTemplateRule>> _apiTemplates =
            new Dictionary<string, List<ApiTemplateRule>>(StringComparer.OrdinalIgnoreCase);
        private static volatile Dictionary<string, string> _apiCrossFallback =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private static volatile string[] _wildcardRootKeys = Array.Empty<string>();

        private static readonly ConcurrentDictionary<string, Dictionary<string, ScenarioFragment>> _scenarios =
            new ConcurrentDictionary<string, Dictionary<string, ScenarioFragment>>(StringComparer.Ordinal);
        private static readonly ConcurrentDictionary<string, byte> _scenarioFetching =
            new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);

        public static void Initialize(MelonLogger.Instance log)
        {
            Log = log;
            try
            {
                Directory.CreateDirectory(RootDir);
                Directory.CreateDirectory(CacheDir);
                LoadOrCreateConfig();

                Restore();
                TickSync();
            }
            catch (Exception ex)
            {
                Log?.Error($"[LilytransStore] Initialize failed: {ex.Message}");
            }
        }

        private static DateTime _lastConfigWriteUtc = DateTime.MinValue;

        internal static void MarkConfigSaved(string path)
        {
            try { _lastConfigWriteUtc = File.GetLastWriteTimeUtc(path); } catch { }
        }

        internal static bool IsAllowedCdnUrl(string url, bool allowCustom)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https" ||
                !u.IsDefaultPort || u.UserInfo.Length != 0 || u.AbsolutePath.Contains("..")) return false;
            if (allowCustom) return true;
            const string repo = "/kekwkekw/lilyange-ko";
            return string.Equals(u.Host, "raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase) &&
                (u.AbsolutePath.Equals(repo, StringComparison.OrdinalIgnoreCase) ||
                 u.AbsolutePath.StartsWith(repo + "/", StringComparison.OrdinalIgnoreCase));
        }

        public static bool TryReloadConfigIfChanged()
        {
            string path = Path.Combine(RootDir, "config.json");
            if (!File.Exists(path)) return false;
            try
            {
                DateTime mtime = File.GetLastWriteTimeUtc(path);
                if (mtime <= _lastConfigWriteUtc) return false;
                var previous=Config;
                LoadOrCreateConfig();
                return !ReferenceEquals(previous,Config);
            }
            catch { return false; }
        }

        private static void LoadOrCreateConfig()
        {
            string path = Path.Combine(RootDir, "config.json");
            if (File.Exists(path))
            {
                try
                {
                    var stamp=File.GetLastWriteTimeUtc(path);
                    using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
                    var root = doc.RootElement;
                    string cdnUrl = GetStr(root, "CdnBaseUrl", LilyModConfig.DefaultCdnBaseUrl);
                    if (string.IsNullOrWhiteSpace(cdnUrl))
                        cdnUrl = LilyModConfig.DefaultCdnBaseUrl;
                    Config = new LilyModConfig
                    {
                        CdnBaseUrl = cdnUrl,
                        AllowCustomCdnUrl = GetBool(root, "AllowCustomCdnUrl", false),
                        EnableDebugLog = GetBool(root, "EnableDebugLog", false),
                        UseLocalCdn = GetBool(root, "UseLocalCdn", false),
                        EnableApiTranslation = GetBool(root, "EnableApiTranslation", true),
                        DisplayLanguage = DisplayLanguage(GetStr(root,"DisplayLanguage","ko")),
                        LegacyFontMode = PresentationRules.Mode(GetStr(root,"LegacyFontMode","auto")),
                        EnableUiTranslation = GetBool(root, "EnableUiTranslation", true),
                        EnableScenarioTranslation = GetBool(root, "EnableScenarioTranslation", true),
                        EnableImageTranslation = GetBool(root, "EnableImageTranslation", true),
                        EnableAuthCapture = GetBool(root, "EnableAuthCapture", false) && CaptureExpiry(root)>DateTime.UtcNow,
                        CaptureUntilUtc = CaptureExpiry(root),
                        GachaCaptureUntilUtc = CaptureExpiry(root,"GachaCaptureUntilUtc"),
                        CaptureMode = GetStr(root, "CaptureMode", "strict"),
                        MaxDebugLogs = GetInt(root, "MaxDebugLogs", 200),
                        TargetFrameRate = GetInt(root, "TargetFrameRate", 0),
                        EnableNetworkStabilityPatch = GetBool(root, "EnableNetworkStabilityPatch", true),
                        AssetBundleTimeoutSeconds = GetInt(root, "AssetBundleTimeoutSeconds", 30),
                        AssetBundleRetryCount = GetInt(root, "AssetBundleRetryCount", 3),
                        MaxConcurrentWebRequests = GetInt(root, "MaxConcurrentWebRequests", 8),
                        DialogueWindowAlpha = GetFloat(root, "DialogueWindowAlpha", -1f),
                        DialogueAuthorNameAlpha = GetFloat(root, "DialogueAuthorNameAlpha", -1f),
                        EnableTextReadability = GetBool(root, "EnableTextReadability", true),
                        ReadabilityAlphaThreshold = GetFloat(root, "ReadabilityAlphaThreshold", 0.85f),
                        MessageTextColorHex = GetStr(root, "MessageTextColorHex", "FFFFFFFF"),
                        NameTextColorHex = GetStr(root, "NameTextColorHex", "FFFFFFFF"),
                        OutlineColorHex = GetStr(root, "OutlineColorHex", "242424EB"),
                        OutlineDistance = GetFloat(root, "OutlineDistance", 2.0f),
                        FaceDilate = GetFloat(root, "FaceDilate", 0.3f),
                        OutlineWidth = GetFloat(root, "OutlineWidth", 0.3f),
                        OutlineSoftness = GetFloat(root, "OutlineSoftness", 0.01f),
                    };
                    _lastConfigWriteUtc=stamp;
                    return;
                }
                catch (Exception ex)
                {
                    Log?.Warning($"[LilytransStore] Invalid config preserved ({ex.GetType().Name}); retaining settings.");
                    return;
                }
            }

            Config = new LilyModConfig();
            try
            {
                using var ms = new MemoryStream();
                using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
                {
                    w.WriteStartObject();
                    w.WriteString("CdnBaseUrl", Config.CdnBaseUrl);
                    w.WriteBoolean("AllowCustomCdnUrl", Config.AllowCustomCdnUrl);
                    w.WriteBoolean("EnableDebugLog", Config.EnableDebugLog);
                    w.WriteBoolean("UseLocalCdn", Config.UseLocalCdn);
                    w.WriteBoolean("EnableApiTranslation", Config.EnableApiTranslation);
                    w.WriteString("DisplayLanguage", Config.DisplayLanguage);
                    w.WriteString("LegacyFontMode",Config.LegacyFontMode);
                    w.WriteBoolean("EnableUiTranslation", Config.EnableUiTranslation);
                    w.WriteBoolean("EnableScenarioTranslation", Config.EnableScenarioTranslation);
                    w.WriteBoolean("EnableImageTranslation", Config.EnableImageTranslation);
                    w.WriteBoolean("EnableAuthCapture", Config.EnableAuthCapture);
                    w.WriteString("CaptureMode", Config.CaptureMode);
                    w.WriteNumber("MaxDebugLogs", Config.MaxDebugLogs);
                    w.WriteNumber("TargetFrameRate", Config.TargetFrameRate);
                    w.WriteBoolean("EnableNetworkStabilityPatch", Config.EnableNetworkStabilityPatch);
                    w.WriteNumber("AssetBundleTimeoutSeconds", Config.AssetBundleTimeoutSeconds);
                    w.WriteNumber("AssetBundleRetryCount", Config.AssetBundleRetryCount);
                    w.WriteNumber("MaxConcurrentWebRequests", Config.MaxConcurrentWebRequests);
                    w.WriteNumber("DialogueWindowAlpha", Config.DialogueWindowAlpha);
                    w.WriteNumber("DialogueAuthorNameAlpha", Config.DialogueAuthorNameAlpha);
                    w.WriteBoolean("EnableTextReadability", Config.EnableTextReadability);
                    w.WriteNumber("ReadabilityAlphaThreshold", Config.ReadabilityAlphaThreshold);
                    w.WriteString("MessageTextColorHex", Config.MessageTextColorHex);
                    w.WriteString("NameTextColorHex", Config.NameTextColorHex);
                    w.WriteString("OutlineColorHex", Config.OutlineColorHex);
                    w.WriteNumber("OutlineDistance", Config.OutlineDistance);
                    w.WriteNumber("FaceDilate", Config.FaceDilate);
                    w.WriteNumber("OutlineWidth", Config.OutlineWidth);
                    w.WriteNumber("OutlineSoftness", Config.OutlineSoftness);
                    w.WriteEndObject();
                }
                File.WriteAllBytes(path, ms.ToArray());
                _lastConfigWriteUtc = File.GetLastWriteTimeUtc(path);
            }
            catch (Exception ex)
            {
                Log?.Warning($"[LilytransStore] Could not save default config.json: {ex.Message}");
            }
        }

        private static int GetInt(JsonElement el, string prop, int defVal)
        {
            if (el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int res))
                return res;
            return defVal;
        }

        private static float GetFloat(JsonElement el, string prop, float defVal)
        {
            if (el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetSingle(out float res))
                return res;
            return defVal;
        }

        private static Action PrepareCore(string baseDir, Dictionary<string,string> files = null)
        {
            JsonDocument Read(string name)
            {
                string rel = "translations/ko/" + name + ".json";
                return CheckFile(Path.Combine(baseDir,rel), files?[rel]);
            }
            var ui = LoadStringMap(Read("ui"), "ui.json");
            var names = LoadStringMap(Read("names"), "names.json");
            var (scIdx, scSha) = LoadScenarioIndexWithSha(Read("scenario_index"));
            var apiDict = LoadApiDict(Read("api_dict"));
            var apiTpl = LoadApiTemplates(Read("api_templates"));
            if (files != null) CheckFile(Path.Combine(baseDir,CoreFiles.Last()),files[CoreFiles.Last()]);

            AddKnownTitles(baseDir,files,ui,apiDict);
            var (apiCross, wildcardRoots) = BuildApiIndexes(apiDict, apiTpl);
            var nextDisplay = DisplayCatalog.Build(apiDict);

            if(ui.Count==0 || names.Count==0 || scIdx.Count==0 || scIdx.Count!=scSha.Count || apiDict.Count==0 || apiTpl.Count==0 ||
                scIdx.Any(x=>!SafeRel(x.Value,"translations/ko/scenarios/",".json") || !scSha.TryGetValue(x.Key,out var hash) || !ValidHash(hash)))
                throw new InvalidDataException("incomplete core");
            var paths=apiDict.Values.SelectMany(x=>x.Keys).Concat(apiTpl.Values.SelectMany(x=>x).SelectMany(x=>x.Paths))
                .Distinct().ToDictionary(x=>x,x=>x.Split('.'));
            var rootMap=new Dictionary<string,string[]>(StringComparer.OrdinalIgnoreCase);
            foreach(var ep in apiDict.Keys.Concat(apiTpl.Keys).Distinct()) {
                var keys=new HashSet<string>(wildcardRoots);
                if(apiDict.TryGetValue(ep,out var dict))foreach(var path in dict.Keys)AddRootKey(keys,path);
                if(apiTpl.TryGetValue(ep,out var list))foreach(var rule in list)foreach(var path in rule.Paths)AddRootKey(keys,path);
                rootMap[ep]=keys.ToArray();
            }
            return () => {
            lock (Gate) {
            RetryAfter.Clear();
            foreach (var name in _scenarios.Keys)
                if(!_scenarioSha.TryGetValue(name,out var before) || !scSha.TryGetValue(name,out var after) || before!=after)
                    _scenarios.TryRemove(name,out _);
            nextDisplay.Inherit(displayCatalog);
            displayCatalog=nextDisplay;
            _paths=paths;
            _roots=rootMap;
            PendingUiReload=CoreReady;
            CoreRoot=baseDir;
            _ui = ui;
            _names = names;
            _scenarioIndex = scIdx;
            _scenarioSha = scSha;
            _apiDict = apiDict;
            _apiTemplates = apiTpl;
            _apiCrossFallback = apiCross;
            _wildcardRootKeys = wildcardRoots;
            ReindexLabels();
            Interlocked.Increment(ref _edition);
            CoreReady = ui.Count > 0 || names.Count > 0 || scIdx.Count > 0 || apiDict.Count > 0 || apiTpl.Count > 0;
            }
            };

        }

        private static void LoadCoreFromDir(string dir) => PrepareCore(dir)();

        public static void StopBackgroundSync() => SyncLifetime.Cancel();

        private static async Task SyncWithRetryAsync()
        {
            if (Interlocked.Exchange(ref _syncRunning, 1) != 0) return;
            var cancellationToken = SyncLifetime.Token;
            try
            {
                var cycle=new SyncCycle();
                SetCaption(CoreReady?"checking":"started");
                // Initial attempt plus three retries, allowing VPN/network recovery after login.
                for (int attempt = 1; attempt <= 4; attempt++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Log?.Msg($"[LilytransStore] CDN sync attempt {attempt}/4.");
                    if (await SyncFromCdnAsync(cancellationToken,cycle).ConfigureAwait(false)) return;
                    cancellationToken.ThrowIfCancellationRequested();
                    if (cycle.Reason=="schema") {
                        Log?.Warning("[LilytransStore] Unsupported CDN schema. Keeping cache until next periodic check.");
                        return;
                    }
                    var until=LimitedUntil(Config.CdnBaseUrl);
                    if(until>Environment.TickCount64) {
                        Volatile.Write(ref nextSync,until);
                        Log?.Msg("[LilytransStore] CDN retry deferred by server.");
                        return;
                    }
                    if (attempt == 4) break;
                    Log?.Warning("[LilytransStore] CDN incomplete; retrying in 30 seconds.");
                    await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
                }
                Log?.Warning("[LilytransStore] CDN retries exhausted; retaining verified cache until next periodic check.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            finally { Volatile.Write(ref _syncRunning, 0); }
        }

        private static long _edition;
        internal static long UiEdition => Interlocked.Read(ref _edition);
        internal static bool TranslateAtEdition(string source, out string ko, out long edition)
        {
            lock (Gate) {
                edition=_edition;
                return TryTranslateUiCurrent(source,out ko);
            }
        }

        public static bool TryTranslateUi(string jp, out string ko)
        { lock(Gate) return TryTranslateUiCurrent(jp,out ko); }

        private static bool TryTranslateUiCurrent(string jp, out string ko)
        {
            ko = null;
            if (!Config.EnableUiTranslation || string.IsNullOrEmpty(jp) || IsShortAsciiOrNumber(jp))
                return false;

            var ui = _ui;
            if (ui.TryGetValue(jp, out ko)) return true;

            string norm = jp.IndexOf('\r') >= 0 ? jp.Replace("\r\n", "\n") : jp;
            if (!ReferenceEquals(norm, jp) && ui.TryGetValue(norm, out ko)) return true;

            string trimmed = norm.Trim();
            if (trimmed.Length > 0 && !ReferenceEquals(trimmed, norm) && !IsShortAsciiOrNumber(trimmed) && ui.TryGetValue(trimmed, out ko))
                return true;

            if (ApiLabel(norm,out ko) || (norm!=trimmed && ApiLabel(trimmed,out ko)))return true;
            if (_names.TryGetValue(jp, out ko) || (!ReferenceEquals(trimmed, jp) && _names.TryGetValue(trimmed, out ko)))
                return true;

            var apiCross = _apiCrossFallback;
            if (apiCross != null && apiCross.Count > 0)
            {
                if (apiCross.TryGetValue(jp, out ko)) return true;
                if (!ReferenceEquals(norm, jp) && apiCross.TryGetValue(norm, out ko)) return true;
                if (!ReferenceEquals(trimmed, norm) && trimmed.Length > 0 && apiCross.TryGetValue(trimmed, out ko)) return true;
            }

            // Asset-backed UI labels can bypass the translated API response. Reuse only
            // complete registered leaf rules, with the same ambiguity/withheld guards.
            if ((trimmed.Length <= 8192 && ContainsJapanese(trimmed) && TryTranslateUiLabel(trimmed, out ko, nested: false)) ||
                TryTranslateUiRules(trimmed, out ko))
            {
                // Some approved fragments carry an edge newline. A split span
                // no longer owns that separator, but a complete fragment does.
                if (ko.StartsWith('\n') || ko.EndsWith('\n'))
                {
                    int start = jp.Length - jp.AsSpan().TrimStart().Length;
                    int end = jp.AsSpan().TrimEnd().Length;
                    ko = jp[..start] + ko.Trim('\n') + jp[end..];
                }
                return true;
            }
            if (TryTranslateUiPattern(trimmed, out ko)) return true;

            // Serialized rich text may wrap independently translated labels in formatting tags.
            // Preserve tags, numeric spans and whitespace; never replace arbitrary substrings.
            var spans = Regex.Split(jp, @"(<[^<>]+>|\r\n|\n|\r)");
            if (spans.Length > 1)
            {
                bool changed = false;
                for (int i = 0; i < spans.Length; i++)
                {
                    string span = spans[i];
                    if (string.IsNullOrWhiteSpace(span) || span.StartsWith("<")) continue;
                    string body = span.Trim();
                    if (TryTranslateUi(body, out string translated) && translated != body)
                    {
                        int start = span.IndexOf(body, StringComparison.Ordinal);
                        spans[i] = span.Substring(0, start) + translated + span.Substring(start + body.Length);
                        changed = true;
                    }
                }
                if (changed) { ko = string.Concat(spans); return true; }
            }
            return false;
        }

        private static bool TryTranslateUiRules(string source, out string ko)
        {
            ko = null;
            if (source.Length > 8192 || !_apiTemplates.TryGetValue("/__ui", out var rules)) return false;
            string normalized = NormalizeFullWidthDigits(source);
            foreach (var rule in rules)
            {
                if (rule.Method != "UI" || rule.CompiledRegex == null) continue;
                try
                {
                    var match = rule.CompiledRegex.Match(normalized);
                    if (!match.Success || match.Index != 0 || match.Length != source.Length) continue;
                    Dictionary<int, string> captures = null;
                    bool unresolved = false;
                    foreach (int index in rule.TranslateCaptures)
                    {
                        if (index < 0 || index >= match.Groups.Count - 1) { unresolved = true; break; }
                        // Folding digits is length-preserving. Use the original spelling
                        // for label keys, including names with full-width digits.
                        var group = match.Groups[index + 1];
                        string labelKo = source.Substring(group.Index, group.Length);
                        if (ContainsJapanese(labelKo) && !TryTranslateUiLabel(labelKo, out labelKo))
                        { unresolved = true; break; }
                        captures ??= new Dictionary<int, string>();
                        captures[index] = labelKo;
                    }
                    // Reject the composite rule if a required label is unresolved.
                    if (unresolved) continue;
                    ko = FormatRegexTemplate(match, rule.KoFormat, captures);
                    if (ko != source) return true;
                }
                catch (RegexMatchTimeoutException) { }
            }
            ko = null;
            return false;
        }

        private static bool TryTranslateUiLabel(string source, out string ko, bool nested = true)
        {
            ko = null;
            string label = source.Replace("\r\n", "\n").Trim();
            // The story list can be opened before /quest_index. Its chapter labels
            // refer to the same approved titles even in a fresh Japanese session.
            if (Config.EnableApiTranslation && _apiDict.TryGetValue("/quest_index",out var quest) &&
                quest.TryGetValue("quest_canvas.chapter_list[*].chapter_name",out var chapters) &&
                chapters.TryGetValue(label,out ko) && !string.IsNullOrWhiteSpace(ko))return true;
            if (_ui.TryGetValue(label, out ko) || ApiLabel(label,out ko) || _names.TryGetValue(label, out ko) ||
                (_apiCrossFallback != null && _apiCrossFallback.TryGetValue(label, out ko)))
                return !ContainsJapanese(ko);

            // Only registered, complete leaf rules are eligible. No recursive UI calls.
            string normalized = NormalizeFullWidthDigits(label);
            string candidate = null;
            foreach (var rules in _apiTemplates.Values)
            foreach (var rule in rules)
            {
                bool titleRule = rule.Id != null &&
                    (rule.Id.StartsWith("title_stem_", StringComparison.Ordinal) ||
                     rule.Id.StartsWith("main_quest_", StringComparison.Ordinal) ||
                     rule.Id.StartsWith("event_stage_", StringComparison.Ordinal) ||
                     rule.Id.StartsWith("date_story_number_", StringComparison.Ordinal) ||
                     rule.Id.StartsWith("h_story_number_", StringComparison.Ordinal));
                if (rule.CompiledRegex == null || rule.TranslateCaptures.Length != 0 ||
                    (rule.Method != "UI" && !titleRule)) continue;
                try
                {
                    var match = rule.CompiledRegex.Match(normalized);
                    if (!match.Success || match.Index != 0 || match.Length != normalized.Length) continue;
                    bool numericLabel = true;
                    for (int i = 1; i < match.Groups.Count; i++)
                        if (ContainsJapanese(match.Groups[i].Value) || ContainsHangul(match.Groups[i].Value))
                        { numericLabel = false; break; }
                    if (!numericLabel) continue;
                    string translated = FormatRegexTemplate(match, rule.KoFormat);
                    // An enclosing prompt owns the separators around an inserted label.
                    if (nested) translated = translated.Trim('\r','\n');
                    if (ContainsJapanese(translated)) continue;
                    if (candidate != null && candidate != translated) return false;
                    candidate = translated;
                }
                catch (RegexMatchTimeoutException) { }
            }
            ko = candidate;
            return ko != null;
        }

        private static readonly Regex RxPartChapter = new Regex(@"^(\d+)部(\d+)章(?:\s*(.+))?$", RegexOptions.Compiled);
        private static readonly Regex RxStoryNum = new Regex(@"^ストーリー(\d+)$", RegexOptions.Compiled);
        private static readonly Regex RxPrologueNum = new Regex(@"^プロローグ(\d+)$", RegexOptions.Compiled);
        private static readonly Regex RxSeconds = new Regex(@"^(\d+)秒$", RegexOptions.Compiled);
        private static readonly Regex RxMinutes = new Regex(@"^(\d+)分$", RegexOptions.Compiled);
        private static readonly Regex RxHours = new Regex(@"^(\d+)時間$", RegexOptions.Compiled);
        // A countdown arrives as one string; translating individual units cannot match it.
        private static readonly Regex RxDuration = new Regex(
            @"^(?:(?<remaining>あと|残り)\s*)?(?:(?<days>\d+)日(?:と(?=\d))?\s*)?(?:(?<hours>\d+)時間(?:と(?=\d))?\s*)?(?:(?<minutes>\d+)分(?:と(?=\d))?\s*)?(?:(?<seconds>\d+(?:\.\d+)?)\s*秒)?$",
            RegexOptions.Compiled);
        private static readonly Regex RxUntilDate = new Regex(@"^(\d{1,2}/\d{1,2}\s+\d{1,2}:\d{2})\s*まで$", RegexOptions.Compiled);
        private static readonly Regex RxRemainDays = new Regex(@"^あと\s*(\d+)\s*日$", RegexOptions.Compiled);
        private static readonly Regex RxSuffixNum = new Regex(@"^(.+?)(\d+)$", RegexOptions.Compiled);

        private static bool TryTranslateUiPattern(string s, out string ko)
        {
            ko = null;
            if (string.IsNullOrEmpty(s) || s.Length > 60) return false;
            string half = NormalizeFullWidthDigits(s);

            var m = RxStoryNum.Match(half);
            if (m.Success) { ko = $"스토리 {m.Groups[1].Value}"; return true; }

            m = RxPrologueNum.Match(half);
            if (m.Success) { ko = $"프롤로그 {m.Groups[1].Value}"; return true; }

            m = RxPartChapter.Match(half);
            if (m.Success)
            {
                string rest = m.Groups[3].Success ? m.Groups[3].Value.Trim() : "";
                if (!string.IsNullOrEmpty(rest) && TryTranslateUiLabel(rest, out var restKo)) rest = restKo;
                ko = string.IsNullOrEmpty(rest)
                    ? $"{m.Groups[1].Value}부 {m.Groups[2].Value}장"
                    : $"{m.Groups[1].Value}부 {m.Groups[2].Value}장 {rest}";
                return true;
            }

            m = RxDuration.Match(half);
            if (m.Success)
            {
                var parts = new List<string>(4);
                if (m.Groups["days"].Success) parts.Add(m.Groups["days"].Value + "일");
                if (m.Groups["hours"].Success) parts.Add(m.Groups["hours"].Value + "시간");
                if (m.Groups["minutes"].Success) parts.Add(m.Groups["minutes"].Value + "분");
                if (m.Groups["seconds"].Success) parts.Add(m.Groups["seconds"].Value + "초");
                if (parts.Count > 0)
                {
                    ko = string.Join(" ", parts);
                    if (m.Groups["remaining"].Success) ko += " 남음";
                    return true;
                }
            }

            m = RxSeconds.Match(half);
            if (m.Success) { ko = $"{m.Groups[1].Value}초"; return true; }

            m = RxMinutes.Match(half);
            if (m.Success) { ko = $"{m.Groups[1].Value}분"; return true; }

            m = RxHours.Match(half);
            if (m.Success) { ko = $"{m.Groups[1].Value}시간"; return true; }

            m = RxUntilDate.Match(half);
            if (m.Success) { ko = $"{m.Groups[1].Value}까지"; return true; }

            m = RxRemainDays.Match(half);
            if (m.Success) { ko = $"{m.Groups[1].Value}일 남음"; return true; }

            m = RxSuffixNum.Match(half);
            if (m.Success && _ui.TryGetValue(m.Groups[1].Value, out var baseKo))
            {
                ko = $"{baseKo} {m.Groups[2].Value}";
                return true;
            }

            return false;
        }

        public static bool TryTranslateName(string jp, out string ko)
        { lock(Gate) return TryTranslateNameCurrent(jp,out ko); }

        private static bool TryTranslateNameCurrent(string jp, out string ko)
        {
            ko = null;
            if (!Config.EnableUiTranslation || string.IsNullOrEmpty(jp) || IsShortAsciiOrNumber(jp))
                return false;


            if (_names.TryGetValue(jp, out ko)) return true;
            string trimmed = jp.Trim();
            if (trimmed.Length > 0 && _names.TryGetValue(trimmed, out ko)) return true;
            return _ui.TryGetValue(jp, out ko) || (trimmed.Length > 0 && _ui.TryGetValue(trimmed, out ko));
        }

        static readonly Dictionary<string,long> RetryAfter=new(StringComparer.Ordinal);
        internal static volatile int StoryRevision;
        internal static bool CanFetchStory(string script,long now)=>!RetryAfter.TryGetValue(script,out long until) || now>=until;
        internal static void DeferStory(string script,long now)=>RetryAfter[script]=now+15000;
        public static void PreloadScenario(string scriptName,bool retry=false)
        {
            lock(Gate) {
                if(string.IsNullOrEmpty(scriptName) || !_scenarioSha.ContainsKey(scriptName) || _scenarios.ContainsKey(scriptName))return;
                if(_scenarioFetching.ContainsKey(scriptName) || !CanFetchStory(scriptName,Environment.TickCount64))return;
                retry|=RetryAfter.ContainsKey(scriptName);
                if(TryLoadScenarioLocal(scriptName,out var loaded,out _)){
                    _scenarios[scriptName]=loaded;
                    RetryAfter.Remove(scriptName);
                    if(retry)StoryRevision++;
                    return;
                }
                if(!Online) { DeferStory(scriptName,Environment.TickCount64);return; }
                if(_scenarioFetching.TryAdd(scriptName,1))
                    _=Task.Run(()=>FetchScenarioFromCdnAsync(scriptName));
            }
        }

        public static bool TryTranslateScenario(string scriptName, int lineIndex, int inlineIndex, string incomingText, string playerName, out string ko)
            =>TryTranslateScenario(scriptName,lineIndex,inlineIndex,incomingText,playerName,null,out ko);

        internal static bool TryTranslateScenario(string scriptName,int lineIndex,int inlineIndex,string incomingText,string playerName,string template,out string ko)
        { lock(Gate) return TryTranslateScenarioCurrent(scriptName,lineIndex,inlineIndex,incomingText,playerName,template,out ko); }

        private static bool TryTranslateScenarioCurrent(string scriptName, int lineIndex, int inlineIndex, string incomingText, string playerName, string template, out string ko)
        {
            ko = null;
            if (!Config.EnableScenarioTranslation || string.IsNullOrEmpty(scriptName) || string.IsNullOrEmpty(incomingText))
                return false;

            PreloadScenario(scriptName);
            if (!_scenarios.TryGetValue(scriptName,out var frags)){Interlocked.Increment(ref Misses);return false;}

            string key = $"{lineIndex}:{inlineIndex}";
            if (!frags.TryGetValue(key, out var frag) || string.IsNullOrEmpty(frag.TextKo))
            {
                Interlocked.Increment(ref Misses);
                return false;
            }

            string normIncoming = incomingText.IndexOf('\r') >= 0 ? incomingText.Replace("\r\n", "\n") : incomingText;

            if (frag.Mode == 0)
            {
                if (VerifyGuard(incomingText, normIncoming, frag.GuardSha256))
                {
                    ko = frag.TextKo;
                    Interlocked.Increment(ref Hits);
                    return true;
                }
                Interlocked.Increment(ref GuardMismatches);
                return false;
            }

            if (frag.Mode == 1)
            {
                if (string.IsNullOrEmpty(playerName))
                {
                    Interlocked.Increment(ref GuardMismatches);
                    return false;
                }

                // Use the script's actual token positions only if expanding
                // them reproduces this exact line. The source guard still applies.
                const string token="{G_PlayerName}";
                bool authored=template?.Contains(token)==true && template.Replace(token,playerName)==incomingText;
                string templatedRaw = authored ? template.Replace(token,"{PLAYER_NAME}") : incomingText.Replace(playerName, "{PLAYER_NAME}");
                string templatedNorm = templatedRaw.Replace("\r\n","\n");
                if (VerifyGuard(templatedRaw, templatedNorm, frag.GuardSha256))
                {
                    ko = frag.TextKo.Replace("{PLAYER_NAME}", playerName);
                    Interlocked.Increment(ref Hits);
                    return true;
                }
                // Tag-safe fallback when playerName is short ASCII (e.g. "e") inside rich-text tags
                if (incomingText.IndexOf('<') >= 0)
                {
                    string safeRaw = ReplaceOutsideTags(incomingText, playerName, "{PLAYER_NAME}");
                    string safeNorm = ReplaceOutsideTags(normIncoming, playerName, "{PLAYER_NAME}");
                    if (VerifyGuard(safeRaw, safeNorm, frag.GuardSha256))
                    {
                        ko = frag.TextKo.Replace("{PLAYER_NAME}", playerName);
                        Interlocked.Increment(ref Hits);
                        return true;
                    }
                }
                Interlocked.Increment(ref GuardMismatches);
                return false;
            }

            Interlocked.Increment(ref Misses);
            return false;
        }

        private static string ReplaceOutsideTags(string input, string needle, string replacement)
        {
            if (string.IsNullOrEmpty(input) || string.IsNullOrEmpty(needle)) return input;
            var sb = new StringBuilder(input.Length + 16);
            int i = 0;
            while (i < input.Length)
            {
                int lt = input.IndexOf('<', i);
                if (lt < 0)
                {
                    sb.Append(input.Substring(i).Replace(needle, replacement));
                    break;
                }
                if (lt > i)
                    sb.Append(input.Substring(i, lt - i).Replace(needle, replacement));
                int gt = input.IndexOf('>', lt);
                if (gt < 0)
                {
                    sb.Append(input.Substring(lt));
                    break;
                }
                sb.Append(input, lt, gt - lt + 1);
                i = gt + 1;
            }
            return sb.ToString();
        }

        private static bool VerifyGuard(string raw, string norm, string expectedSha)
        {
            if (string.IsNullOrEmpty(expectedSha)) return false;
            if (string.Equals(Sha256Hex(raw), expectedSha, StringComparison.OrdinalIgnoreCase)) return true;
            if (!ReferenceEquals(raw, norm) && string.Equals(Sha256Hex(norm), expectedSha, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static string ResolveScenarioRelPath(string scriptName)
        {
            if (_scenarioIndex.TryGetValue(scriptName, out string mapped) && !string.IsNullOrEmpty(mapped))
            {
                return mapped.StartsWith("translations/", StringComparison.Ordinal)
                    ? mapped
                    : $"translations/ko/scenarios/{mapped.TrimStart('/')}";
            }

            int idx = scriptName.IndexOf('_');
            string group = idx > 0 ? scriptName.Substring(0, idx) : "misc";
            return $"translations/ko/scenarios/{group}/{scriptName}.json";
        }

        private static bool TryLoadScenarioLocal(string scriptName, out Dictionary<string, ScenarioFragment> frags, out bool hashFresh)
        {
            frags = null;
            hashFresh = true;
            string relPath = ResolveScenarioRelPath(scriptName).Replace('/', Path.DirectorySeparatorChar);
            if(!_scenarioSha.TryGetValue(scriptName,out var expected) || !ValidHash(expected))return false;
            try {
                byte[] bytes=null;
                foreach(var folder in new[]{CoreRoot,CacheDir}) {
                    if(folder==null)continue;
                    var path=Path.Combine(folder,relPath);
                    bytes=ReadVerified(path,expected);
                    if(bytes!=null)break;
                }
                if(bytes==null) bytes=ReadSeed(relPath.Replace('\\','/'),expected);
                if(bytes==null)return false;
                frags=ParseScenarioJson(Encoding.UTF8.GetString(bytes));
                return frags!=null && frags.Count>0;
            } catch {return false;}
        }

        private static async Task FetchScenarioFromCdnAsync(string scriptName)
        {
            try {
                string expected,relPath;
                lock(Gate) {
                    if(!_scenarioSha.TryGetValue(scriptName,out expected))return;
                    relPath=ResolveScenarioRelPath(scriptName);
                }
                var bytes=await Download(relPath,expected,SyncLifetime.Token);
                SyncLifetime.Token.ThrowIfCancellationRequested();
                var parsed=ParseScenarioJson(Encoding.UTF8.GetString(bytes));
                if(parsed==null || parsed.Count==0)return;
                lock(Gate) {
                    if(!_scenarioSha.TryGetValue(scriptName,out var current) || current!=expected)return;
                    AtomicWriteBytes(Path.Combine(CacheDir,relPath),bytes);
                    _scenarios[scriptName]=parsed;
                    RetryAfter.Remove(scriptName);
                    StoryRevision++;
                }
            } catch(OperationCanceledException) when(SyncLifetime.IsCancellationRequested) { }
            catch(Exception ex) { Log?.Warning($"[LILY] scenario deferred ({ex.GetType().Name})"); }
            finally {
                lock(Gate) {
                    if(!_scenarios.ContainsKey(scriptName))DeferStory(scriptName,Environment.TickCount64);
                    _scenarioFetching.TryRemove(scriptName,out _);
                }
            }
        }

        public static string TranslateApiJson(string endpoint, string json)
        { lock(Gate) return TranslateApiJsonCurrent(endpoint,json); }

        private static string TranslateApiJsonCurrent(string endpoint, string json,Area screens=Area.None,bool observeOnly=false)
        {
            if (!Config.EnableApiTranslation || string.IsNullOrEmpty(endpoint) || string.IsNullOrEmpty(json))
                return json;

            string epKey = NormalizeEndpoint(endpoint);
            _apiDict.TryGetValue(epKey, out var dictPaths);
            _apiDict.TryGetValue("*", out var wildcardDictPaths);
            _apiTemplates.TryGetValue(epKey, out var rules);
            _apiTemplates.TryGetValue("*", out var wildcardRules);

            bool hasExact = (dictPaths != null && dictPaths.Count > 0) || (rules != null && rules.Count > 0);
            bool hasWildcard = (wildcardDictPaths != null && wildcardDictPaths.Count > 0) || (wildcardRules != null && wildcardRules.Count > 0);
            if (!hasExact && !hasWildcard)
                return json;

            // Fast pre-check when only wildcard ("*") rules apply: skip JSON parse if no wildcard root key exists in response
            if (!json.Contains("\\u") && !HasAnyRootKey(json, _roots.GetValueOrDefault(epKey,_wildcardRootKeys)))
                return json;

            try
            {
                JsonNode root = JsonNode.Parse(json);
                if (root == null) return json;

                bool changed = false;
                string Output(string source,string ko,string path) {
                    if(observeOnly) {
                        ObserveLabel(epKey,path,source,ko);
                        return null;
                    }
                    changed=true;
                    return ko;
                }

                void ApplyDictMap(Dictionary<string, Dictionary<string, string>> pathMap)
                {
                    if (pathMap == null) return;
                    foreach (var kv in pathMap)
                    {
                        var map = kv.Value;
                        if (map == null || map.Count == 0) continue;
                        string pathKey = kv.Key;
                        if (PresentationRules.PersonalPath(pathKey)) continue;
                        var slot=screens==Area.None ? default : DisplayCatalog.Classify(epKey,pathKey);
                        bool present=(screens & slot.Area)!=0;
                        bool allowCross = IsCrossFallbackPath(pathKey);
                        string[] segs = _paths[pathKey];
                        ApplyToPath(root, segs, 0, val =>
                        {
                            // Pass the Japanese field to the model. The UI translates it at assignment time.
                            if (present) {
                                displayCatalog.Observe(val.Contains('\r') ? val.Replace("\r\n","\n") : val);
                                return null;
                            }
                            string ko=ApiValue(map,val,allowCross);
                            return ko==null ? null : Output(val,ko,pathKey);
                        });
                    }
                }

                void ApplyTemplateList(List<ApiTemplateRule> ruleList)
                {
                    if (ruleList == null) return;
                    foreach (var rule in ruleList)
                    {
                        if (rule.CompiledRegex == null || rule.Paths == null) continue;
                        foreach (string pathPattern in rule.Paths)
                        {
                            if (PresentationRules.PersonalPath(pathPattern)) continue;
                            if (rule.Id=="gacha_remaining_days" && (screens & Area.Gacha)!=0 &&
                                DisplayCatalog.Classify(epKey,pathPattern).Field==Field.Banner) continue;
                            string[] segs = _paths[pathPattern];
                            ApplyToPath(root, segs, 0, val =>
                            {
                                string ko=ApiTemplateValue(rule,epKey,pathPattern,val);
                                return ko==null ? null : Output(val,ko,pathPattern);
                            });
                        }
                    }
                }

                ApplyDictMap(dictPaths);
                ApplyDictMap(wildcardDictPaths);
                ApplyTemplateList(rules);
                ApplyTemplateList(wildcardRules);

                return changed ? root.ToJsonString() : json;
            }
            catch
            {
                return json;
            }
        }

        private static string ApiValue(Dictionary<string,string> map,string val,bool allowCross)
        {
            if (map.TryGetValue(val,out string ko)) return ko;
            string norm=val.Contains('\r') ? val.Replace("\r\n","\n") : val;
            if (!ReferenceEquals(norm,val) && map.TryGetValue(norm,out ko)) return ko;
            if (!allowCross) return null;
            if (_apiCrossFallback.TryGetValue(val,out ko) ||
                !ReferenceEquals(norm,val) && _apiCrossFallback.TryGetValue(norm,out ko)) return ko;
            return _names.GetValueOrDefault(val);
        }

        private static string ApiTemplateValue(ApiTemplateRule rule,string ep,string path,string val)
        {
            string normalized=NormalizeFullWidthDigits(val);
            if (ep=="/gacha_index" && path.EndsWith(".banner_date") && normalized.Length<=60) {
                var days=RxRemainDays.Match(normalized);
                if (days.Success) return days.Groups[1].Value+"일";
            }
            try {
                var m=rule.CompiledRegex.Match(normalized);
                if (!m.Success) return null;
                string ko=FormatRegexTemplate(m,rule.KoFormat);
                return ko==val ? null : ko;
            } catch (RegexMatchTimeoutException) { return null; }
              catch (ArgumentException) { return null; }
        }

        private static string FormatRegexTemplate(Match match, string format, IReadOnlyDictionary<int, string> captures = null)
        {
            if (string.IsNullOrEmpty(format)) return match.Value;

            // Support Python/JSON style {0}, {1}, {2}... mapping to regex capture groups 1, 2, 3...
            if (format.IndexOf('{') >= 0)
            {
                // Replace tokens once so a literal {n} inside a label is never evaluated again.
                return Regex.Replace(format, @"\{([0-9]+)\}", token =>
                {
                    if (!int.TryParse(token.Groups[1].Value, out int index) || index >= match.Groups.Count - 1)
                        return token.Value;
                    if (captures != null && captures.TryGetValue(index, out string translated)) return translated;
                    return match.Groups[index + 1].Value;
                });
            }

            // Standard .NET regex replacement syntax ($1, $2...)
            return match.Result(format);
        }

        private static bool HasAnyRootKey(string json, string[] rootKeys)
        {
            if (rootKeys == null || rootKeys.Length == 0) return true;
            for (int i = 0; i < rootKeys.Length; i++)
            {
                string rk = rootKeys[i];
                if (string.IsNullOrEmpty(rk) || rk == "*") return true;
                if (json.IndexOf("\"" + rk + "\"", StringComparison.Ordinal) >= 0)
                    return true;
            }
            return false;
        }

        private static bool IsCrossFallbackPath(string pathKey)
        {
            if (string.IsNullOrEmpty(pathKey)) return false;
            return pathKey.IndexOf("ability", StringComparison.OrdinalIgnoreCase) >= 0
                || pathKey.IndexOf("passive", StringComparison.OrdinalIgnoreCase) >= 0
                || pathKey.IndexOf("ult_", StringComparison.OrdinalIgnoreCase) >= 0
                || pathKey.IndexOf("skill", StringComparison.OrdinalIgnoreCase) >= 0
                || pathKey.IndexOf("equipment", StringComparison.OrdinalIgnoreCase) >= 0
                || pathKey.EndsWith(".name", StringComparison.OrdinalIgnoreCase);
        }

        private static (Dictionary<string, string> CrossFallback, string[] WildcardRoots) BuildApiIndexes(
            Dictionary<string, Dictionary<string, Dictionary<string, string>>> apiDict,
            Dictionary<string, List<ApiTemplateRule>> apiTemplates)
        {
            var cross = new Dictionary<string, string>(StringComparer.Ordinal);
            var ambiguous = new HashSet<string>(StringComparer.Ordinal);
            var roots = new HashSet<string>(StringComparer.Ordinal);

            if (apiDict != null)
            {
                // Only unambiguous translations may cross endpoint boundaries.
                void AddEntries(Dictionary<string, Dictionary<string, string>> pathMap)
                {
                    if (pathMap == null) return;
                    foreach (var kv in pathMap)
                    {
                        if (PresentationRules.PersonalPath(kv.Key) || !IsCrossFallbackPath(kv.Key)) continue;
                        foreach (var pair in kv.Value)
                        {
                            if (pair.Key.Length < 2 || string.IsNullOrEmpty(pair.Value) || ambiguous.Contains(pair.Key))
                                continue;
                            if (cross.TryGetValue(pair.Key, out string previous) && previous != pair.Value)
                            {
                                cross.Remove(pair.Key);
                                ambiguous.Add(pair.Key);
                            }
                            else cross[pair.Key] = pair.Value;
                        }
                    }
                }

                if (apiDict.TryGetValue("/character_ability_info", out var skillMap))
                    AddEntries(skillMap);
                foreach (var epKv in apiDict)
                {
                    if (string.Equals(epKv.Key, "/character_ability_info", StringComparison.OrdinalIgnoreCase))
                        continue;
                    AddEntries(epKv.Value);
                }

                if (apiDict.TryGetValue("*", out var wildMap))
                {
                    foreach (string p in wildMap.Keys)
                        AddRootKey(roots, p);
                }
            }

            if (apiTemplates != null && apiTemplates.TryGetValue("*", out var wildRules))
            {
                foreach (var r in wildRules)
                {
                    if (r.Paths == null) continue;
                    foreach (string p in r.Paths)
                        AddRootKey(roots, p);
                }
            }

            string[] rootArr = new string[roots.Count];
            roots.CopyTo(rootArr);
            return (cross, rootArr);
        }

        private static void AddRootKey(HashSet<string> roots, string pathPattern)
        {
            if (string.IsNullOrEmpty(pathPattern)) return;
            int dot = pathPattern.IndexOf('.');
            string first = dot >= 0 ? pathPattern.Substring(0, dot) : pathPattern;
            int brk = first.IndexOf('[');
            if (brk >= 0) first = first.Substring(0, brk);
            if (!string.IsNullOrEmpty(first))
                roots.Add(first);
        }

        private static void ParsePathSegment(string seg, out string prop, out int wildcardDepth)
        {
            wildcardDepth = 0;
            if (string.IsNullOrEmpty(seg))
            {
                prop = "";
                return;
            }
            if (seg == "*" || seg == "[]" || seg == "[*]")
            {
                prop = "";
                wildcardDepth = 1;
                return;
            }
            int firstBracket = seg.IndexOf('[');
            if (firstBracket < 0)
            {
                prop = seg;
                return;
            }
            prop = seg.Substring(0, firstBracket);
            int pos = firstBracket;
            while (pos < seg.Length)
            {
                if (seg.AsSpan(pos).StartsWith("[]"))
                {
                    wildcardDepth++;
                    pos += 2;
                }
                else if (seg.AsSpan(pos).StartsWith("[*]"))
                {
                    wildcardDepth++;
                    pos += 3;
                }
                else
                {
                    break;
                }
            }
        }

        private static void ApplyToPath(JsonNode node, string[] segs, int idx, Func<string, string> translator)
        {
            if (node == null || idx >= segs.Length) return;

            ParsePathSegment(segs[idx], out string prop, out int wildcardDepth);
            bool isLast = idx == segs.Length - 1;

            if (string.IsNullOrEmpty(prop))
            {
                // Pure wildcard segment (e.g. "*" or "[*]")
                ApplyWildcardLevels(node, Math.Max(1, wildcardDepth), segs, idx, isLast, translator);
                return;
            }

            if (node is JsonObject obj)
            {
                if (!obj.TryGetPropertyValue(prop, out JsonNode child) || child == null) return;

                if (wildcardDepth > 0)
                {
                    ApplyWildcardLevels(child, wildcardDepth, segs, idx, isLast, translator);
                }
                else if (isLast)
                {
                    if (child is JsonValue jv && jv.TryGetValue(out string s) && !string.IsNullOrEmpty(s))
                    {
                        string replaced = translator(s);
                        if (replaced != null) obj[prop] = JsonValue.Create(replaced);
                    }
                }
                else
                {
                    ApplyToPath(child, segs, idx + 1, translator);
                }
            }
            else if (node is JsonArray arr)
            {
                for (int i = 0; i < arr.Count; i++)
                    ApplyToPath(arr[i], segs, idx, translator);
            }
        }

        /// <summary>
        /// Descends 'depth' wildcard container levels supporting BOTH JsonArray elements
        /// and JsonObject property values (e.g. passive_list[*], character_equipment_list[*][*]).
        /// </summary>
        private static void ApplyWildcardLevels(
            JsonNode container,
            int depth,
            string[] segs,
            int idx,
            bool isLast,
            Func<string, string> translator)
        {
            if (container == null || depth <= 0) return;

            if (container is JsonArray arr)
            {
                for (int i = 0; i < arr.Count; i++)
                {
                    JsonNode elem = arr[i];
                    if (elem == null) continue;
                    if (depth > 1)
                    {
                        ApplyWildcardLevels(elem, depth - 1, segs, idx, isLast, translator);
                    }
                    else if (isLast)
                    {
                        if (elem is JsonValue jv && jv.TryGetValue(out string s) && !string.IsNullOrEmpty(s))
                        {
                            string replaced = translator(s);
                            if (replaced != null) arr[i] = JsonValue.Create(replaced);
                        }
                    }
                    else
                    {
                        ApplyToPath(elem, segs, idx + 1, translator);
                    }
                }
            }
            else if (container is JsonObject obj)
            {
                // Snapshot keys so mutating obj[k] on leaf strings never throws collection-modified
                var keys = new List<string>(obj.Count);
                foreach (var kv in obj) keys.Add(kv.Key);

                for (int i = 0; i < keys.Count; i++)
                {
                    string k = keys[i];
                    JsonNode elem = obj[k];
                    if (elem == null) continue;
                    if (depth > 1)
                    {
                        ApplyWildcardLevels(elem, depth - 1, segs, idx, isLast, translator);
                    }
                    else if (isLast)
                    {
                        if (elem is JsonValue jv && jv.TryGetValue(out string s) && !string.IsNullOrEmpty(s))
                        {
                            string replaced = translator(s);
                            if (replaced != null) obj[k] = JsonValue.Create(replaced);
                        }
                    }
                    else
                    {
                        ApplyToPath(elem, segs, idx + 1, translator);
                    }
                }
            }
        }

        public static bool ContainsHangul(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if ((c >= '\uAC00' && c <= '\uD7A3') || (c >= '\u3131' && c <= '\u318E'))
                    return true;
            }
            return false;
        }

        public static bool ContainsJapanese(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if ((c >= '\u3040' && c <= '\u30FF') ||
                    (c >= '\u4E00' && c <= '\u9FFF') ||
                    (c >= '\uFF66' && c <= '\uFF9F'))
                    return true;
            }
            return false;
        }

        public static string Sha256Hex(string s)
        {
            return Sha256BytesHex(Encoding.UTF8.GetBytes(s ?? ""));
        }

        internal static string Sha256SpanHex(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));
        public static string Sha256BytesHex(byte[] bytes) => Sha256SpanHex(bytes);

        public static string Sha256FileHex(string path)
        {
            using var sha = SHA256.Create();
            using var fs = File.OpenRead(path);
            return Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
        }

        public static void AtomicWriteBytes(string path, byte[] bytes)
        {
            string dir = Path.GetDirectoryName(path);
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllBytes(tmp, bytes);
                File.Move(tmp, path, overwrite: true);
            }
            catch (Exception error)
            {
                try { File.Delete(tmp); } catch { }
                if (error is IOException or UnauthorizedAccessException)
                {
                    // ENOSPC on Android, ERROR_DISK_FULL and ERROR_HANDLE_DISK_FULL on Windows.
                    bool full = error is IOException && (error.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027)
                        || (!OperatingSystem.IsWindows() && error.HResult == 28));
                    error.Data["LilyMod.Write"] = full ? "space" : "write";
                }
                throw;
            }
        }

        private static bool IsShortAsciiOrNumber(string s)
        {
            if (s.Length > 12) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c > 0x7F) return false;
                if (!char.IsDigit(c) && c != '.' && c != ',' && c != ':' && c != '/' && c != '-' && c != '+' && c != '%' && c != ' ')
                    return false;
            }
            return true;
        }

        private static string NormalizeFullWidthDigits(string s)
        {
            bool hasFw = false;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] >= '０' && s[i] <= '９') { hasFw = true; break; }
            }
            if (!hasFw) return s;

            char[] buf = s.ToCharArray();
            for (int i = 0; i < buf.Length; i++)
            {
                if (buf[i] >= '０' && buf[i] <= '９')
                    buf[i] = (char)(buf[i] - '０' + '0');
            }
            return new string(buf);
        }

        private static Dictionary<string, string> ParseManifest(string json)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return result;

            void AddEntry(JsonElement el)
            {
                if (el.ValueKind != JsonValueKind.Object) return;
                if (el.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String)
                {
                    string rel = p.GetString();
                    string sha = el.TryGetProperty("sha256", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : "";
                    if (!string.IsNullOrEmpty(rel)) result[rel] = sha;
                }
            }

            if (root.TryGetProperty("core", out var core) && core.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in core.EnumerateObject())
                    AddEntry(prop.Value);
            }
            if (root.TryGetProperty("images", out var img)) AddEntry(img);
            if (root.TryGetProperty("font", out var font)) AddEntry(font);

            if (root.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in files.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String)
                        result[prop.Name] = prop.Value.GetString();
                    else if (prop.Value.ValueKind == JsonValueKind.Object && prop.Value.TryGetProperty("sha256", out var sha))
                        result[prop.Name] = sha.GetString();
                }
            }
            return result;
        }

        private static Dictionary<string, string> LoadStringMap(JsonDocument document, string path)
        {
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            using var doc=document;
            try
            {
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String)
                        dict[prop.Name] = prop.Value.GetString();
                    else throw new InvalidDataException("dictionary value");
                }
            }
            catch (Exception ex)
            {
                Log?.Warning($"[LilytransStore] Failed loading {Path.GetFileName(path)}: {ex.Message}");
                throw;
            }
            return dict;
        }

        private static Dictionary<string, Dictionary<string, Dictionary<string, string>>> LoadApiDict(JsonDocument document)
        {
            var result = new Dictionary<string, Dictionary<string, Dictionary<string, string>>>(StringComparer.OrdinalIgnoreCase);
            using var doc=document;
            try
            {
                foreach (var ep in doc.RootElement.EnumerateObject())
                {
                    if (ep.Value.ValueKind != JsonValueKind.Object) throw new InvalidDataException("api endpoint");
                    var pathMap = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
                    foreach (var jpPath in ep.Value.EnumerateObject())
                    {
                        if (jpPath.Value.ValueKind != JsonValueKind.Object) throw new InvalidDataException("api field");
                        var trMap = new Dictionary<string, string>(StringComparer.Ordinal);
                        foreach (var kv in jpPath.Value.EnumerateObject())
                        {
                            if (kv.Value.ValueKind == JsonValueKind.String)
                                trMap[kv.Name] = kv.Value.GetString();
                            else throw new InvalidDataException("api value");
                        }
                        if (trMap.Count > 0) pathMap[jpPath.Name] = trMap;
                    }
                    if (pathMap.Count > 0) result[ep.Name] = pathMap;
                }
            }
            catch (Exception ex)
            {
                Log?.Warning($"[LilytransStore] Failed loading api_dict.json: {ex.Message}");
                throw;
            }
            return result;
        }

        private static (Dictionary<string, string> Paths, Dictionary<string, string> Shas) LoadScenarioIndexWithSha(JsonDocument document)
        {
            var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var shas = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using var doc=document;
            try
            {
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String)
                        paths[prop.Name] = prop.Value.GetString();
                    else if (prop.Value.ValueKind == JsonValueKind.Object)
                    {
                        if (prop.Value.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String)
                            paths[prop.Name] = p.GetString();
                        if (prop.Value.TryGetProperty("sha256", out var s) && s.ValueKind == JsonValueKind.String)
                            shas[prop.Name] = s.GetString();
                    }
                }
            }
            catch (Exception ex)
            {
                Log?.Warning($"[LilytransStore] Failed loading scenario_index.json: {ex.Message}");
                throw;
            }
            return (paths, shas);
        }

        private static Dictionary<string, List<ApiTemplateRule>> LoadApiTemplates(JsonDocument document)
        {
            var map = new Dictionary<string, List<ApiTemplateRule>>(StringComparer.OrdinalIgnoreCase);
            using var doc=document;
            try
            {
                static string Text(JsonElement item,string name)
                {
                    if(!item.TryGetProperty(name,out var field))return "";
                    if(field.ValueKind!=JsonValueKind.String)throw new InvalidDataException("template "+name);
                    return field.GetString();
                }
                if(doc.RootElement.ValueKind!=JsonValueKind.Array)throw new InvalidDataException("template list");
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if(el.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("template");
                    var rule=new ApiTemplateRule {
                        Id=Text(el,"id"), Endpoint=Text(el,"endpoint"), Method=Text(el,"method"),
                        SourceRegex=Text(el,"source_regex"), KoFormat=Text(el,"ko_format"),
                        Paths=Array.Empty<string>()
                    };
                    if(string.IsNullOrEmpty(rule.SourceRegex)||string.IsNullOrEmpty(rule.KoFormat))
                        throw new InvalidDataException("template rule");
                    if(el.TryGetProperty("paths",out var paths))
                    {
                        if(paths.ValueKind!=JsonValueKind.Array || paths.EnumerateArray().Any(v=>v.ValueKind!=JsonValueKind.String))
                            throw new InvalidDataException("template paths");
                        rule.Paths=paths.EnumerateArray().Select(v=>v.GetString()).ToArray();
                    }
                    try {rule.CompiledRegex=new Regex(rule.SourceRegex,RegexOptions.Compiled,TimeSpan.FromMilliseconds(100));}
                    catch(RegexParseException e){throw new InvalidDataException("template regex",e);}
                    if(rule.Method=="UI" && el.TryGetProperty("translate_captures",out var tc))
                    {
                        if(tc.ValueKind!=JsonValueKind.Array)throw new InvalidDataException("template captures");
                        var indexes=new List<int>();
                        int count=rule.CompiledRegex.GetGroupNumbers().Length-1;
                        foreach(var value in tc.EnumerateArray())
                        {
                            if(value.ValueKind!=JsonValueKind.Number || !value.TryGetInt32(out int index) || index<0 || index>=count)
                                throw new InvalidDataException("template capture index");
                            indexes.Add(index);
                        }
                        rule.TranslateCaptures=indexes.ToArray();
                    }
                    string epKey=NormalizeEndpoint(rule.Endpoint);
                    if(!map.TryGetValue(epKey,out var bucket))map[epKey]=bucket=new List<ApiTemplateRule>();
                    bucket.Add(rule);
                }
            }
            catch (Exception ex)
            {
                Log?.Warning($"[LilytransStore] Failed loading api_templates.json: {ex.Message}");
                throw;
            }
            return map;
        }

        public static bool ShouldTranslateApi(string endpoint)
        { lock(Gate) return ShouldTranslateApiCurrent(endpoint); }

        private static bool ShouldTranslateApiCurrent(string endpoint)
        {
            if (Config == null || !Config.EnableApiTranslation || string.IsNullOrEmpty(endpoint))
                return false;
            string epKey = NormalizeEndpoint(endpoint);
            return (_apiDict != null && (_apiDict.ContainsKey(epKey) || _apiDict.ContainsKey("*")))
                || (_apiTemplates != null && (_apiTemplates.ContainsKey(epKey) || _apiTemplates.ContainsKey("*")));
        }

        private static string NormalizeEndpoint(string ep)
        {
            if (string.IsNullOrEmpty(ep)) return "";
            ep = ep.Trim();
            if (ep == "*") return "*";
            int q = ep.IndexOf('?');
            if (q >= 0) ep = ep.Substring(0, q);
            if (!ep.StartsWith("/")) ep = "/" + ep;
            return ep;
        }

        private static string GetStr(JsonElement root, string name, string fallback)
        {
            if (root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
                return prop.GetString() ?? fallback;
            return fallback;
        }

        private static bool GetBool(JsonElement root, string name, bool fallback)
        {
            if (root.TryGetProperty(name, out var prop) && (prop.ValueKind == JsonValueKind.True || prop.ValueKind == JsonValueKind.False))
                return prop.GetBoolean();
            return fallback;
        }

        private static Dictionary<string, ScenarioFragment> ParseScenarioJson(string json)
        {
            var dict = new Dictionary<string, ScenarioFragment>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(json)) return dict;
            try
            {
                using var doc = JsonDocument.Parse(json);
                JsonElement fragsEl = doc.RootElement;
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("fragments", out var fe) &&
                    fe.ValueKind == JsonValueKind.Object)
                {
                    fragsEl = fe;
                }
                if (fragsEl.ValueKind != JsonValueKind.Object) return dict;
                foreach (var prop in fragsEl.EnumerateObject())
                {
                    if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                    var f = new ScenarioFragment
                    {
                        LineHash = prop.Value.TryGetProperty("lh", out var lh) ? lh.GetString() : "",
                        Mode = prop.Value.TryGetProperty("m", out var m) && m.ValueKind == JsonValueKind.Number ? m.GetInt32() : 0,
                        GuardSha256 = prop.Value.TryGetProperty("g", out var g) ? g.GetString() : "",
                        TextKo = prop.Value.TryGetProperty("t", out var t) ? t.GetString() : "",
                    };
                    if (!string.IsNullOrEmpty(f.TextKo))
                        dict[prop.Name] = f;
                }
            }
            catch (Exception ex)
            {
                Log?.Warning($"[LilytransStore] Failed parsing scenario json: {ex.Message}");
            }
            return dict;
        }
    }
}
