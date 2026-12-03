using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using MelonLoader;

[assembly: MelonInfo(typeof(LilyMod.LilyModCore), "LilyMod", "0.5.16", "LilyAndroid")]
[assembly: MelonGame]

namespace LilyMod
{
    public class LilyModCore : MelonMod
    {
        internal static MelonLogger.Instance Log;
        private int _frameCounter;
        private int _configPollCounter;

        public override void OnInitializeMelon()
        {
            Log = LoggerInstance;
            try
            {
                LilytransStore.Initialize(LoggerInstance);
                var harmony = new HarmonyLib.Harmony("kr.lilymod.android");
                NetworkStabilityPatch.Apply(harmony);
                FontPatch.Apply(harmony);
                UiTextPatch.Apply(harmony);
                NativeUiPatch.Apply(harmony);
                ImagePatch.Apply(harmony);
                DialogueVisualPatch.Apply(harmony);
                NaninovelPatch.Apply(harmony);
                NetworkApiPatch.Apply(harmony);
                if (LilytransStore.Config.TargetFrameRate > 0)
                    UnityEngine.Application.targetFrameRate = LilytransStore.Config.TargetFrameRate;
                if (LilytransStore.Config.EnableAuthCapture)
                    Log.Msg($"[LILY-CAPTURE] Sanitized auth capture ENABLED (mode={LilytransStore.Config.CaptureMode}) -> {AuthCapture.CaptureDir}");
                Log.Msg("[LILY] Initialization complete (v0.5.16).");
            }
            catch (Exception ex)
            {
                Log.Error($"[LILY] OnInitializeMelon failed: {ex}");
            }
        }

        public override void OnDeinitializeMelon() => LilytransStore.StopBackgroundSync();

        public override void OnSceneWasLoaded(int buildIndex, string sceneName)
        {
            try
            {
                FontPatch.EnsureKoreanFontInitialized();
            }
            catch (Exception ex)
            {
                Log?.Warning($"[LILY] OnSceneWasLoaded font init error: {ex.Message}");
            }
        }

        public override void OnUpdate()
        {
            if (LilytransStore.PendingFontReload)
            {
                LilytransStore.PendingFontReload = false;
                try { FontPatch.ReloadFontFromDisk(); }
                catch (Exception ex) { Log?.Warning($"[LILY] Hot font reload failed: {ex.Message}"); }
                return;
            }
            if (LilytransStore.PendingImageReload)
            {
                LilytransStore.PendingImageReload = false;
                try
                {
                    ImagePatch.LoadFromDisk(System.IO.Path.Combine(LilytransStore.CacheDir, "translations", "ko"));
                    ImagePatch.RefreshActiveImages();
                }
                catch (Exception ex) { Log?.Warning($"[LILY] Hot image reload failed: {ex.Message}"); }
                return;
            }
            _configPollCounter++;
            if (_configPollCounter >= 120)
            {
                _configPollCounter = 0;
                UiInspection.PollRequest();
                if (LilytransStore.TryReloadConfigIfChanged())
                {
                    if (LilytransStore.Config.TargetFrameRate > 0)
                        UnityEngine.Application.targetFrameRate = LilytransStore.Config.TargetFrameRate;
                    DialogueVisualPatch.ApplyAllTracked();
                    Log?.Msg($"[LILY] Hot-reloaded config.json (EnableAuthCapture={LilytransStore.Config.EnableAuthCapture}) and refreshed dialogue visuals.");
                }
            }
            if (FontPatch.IsInitialized) return;
            _frameCounter++;
            if (_frameCounter >= 60)
            {
                _frameCounter = 0;
                try { FontPatch.EnsureKoreanFontInitialized(); }
                catch { }
            }
        }
    }

    public static class NaninovelPatch
    {
        private static int _naniLogCount;
        private static string _cachedPlayerName;
        private static DateTime _lastPlayerNameCheck = DateTime.MinValue;

        public static void Apply(HarmonyLib.Harmony harmony)
        {
            PatchSafe(harmony, "Il2CppNaninovel.ScriptManager", "LoadScriptAsync",
                new[] { typeof(string) }, nameof(LoadScriptPrefix), null);

            PatchPrintTextAsync(harmony);

            PatchSafe(harmony, "Il2CppNaninovel.UI.BacklogPanel", "AddMessage",
                new[] {
                    typeof(string), typeof(string), typeof(string),
                    typeof(Il2CppSystem.Nullable<Il2CppNaninovel.PlaybackSpot>)
                }, nameof(BacklogAddMessagePrefix), null);

            PatchSafe(harmony, "Il2CppNaninovel.CharacterManager", "GetDisplayName",
                new[] { typeof(string) }, null, nameof(GetDisplayNamePostfix));

            PatchSafe(harmony, "Il2CppNaninovel.UI.RevealableTextPrinterPanel", "SetAuthorNameText",
                new[] { typeof(string) }, nameof(SetAuthorNameTextPrefix), null);

            PatchChoiceHandler(harmony);

            PatchSafe(harmony, "Il2Cpp.UserDataModel", "set_name",
                new[] { typeof(string) }, nameof(UserDataSetNamePrefix), null);

            PatchSafe(harmony, "Il2CppNaninovel.CustomVariableManager", "SetVariableValue",
                new[] { typeof(string), typeof(string) }, nameof(CustomVarSetPrefix), null);
        }

        private static void UserDataSetNamePrefix(string value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                _cachedPlayerName = value.Trim();
                LilyModCore.Log?.Msg($"[LILY-NANI] Captured player name from UserDataModel: '{_cachedPlayerName}'");
            }
        }

        private static void CustomVarSetPrefix(string name, string value)
        {
            if (string.IsNullOrEmpty(name) || string.IsNullOrWhiteSpace(value)) return;
            if (name.IndexOf("name", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("player", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("user", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                _cachedPlayerName = value.Trim();
                LilyModCore.Log?.Msg($"[LILY-NANI] Captured player name from CustomVar '{name}': '{_cachedPlayerName}'");
            }
        }

        private static void PatchSafe(HarmonyLib.Harmony harmony, string typeName, string methodName,
            Type[] paramTypes, string prefixName, string postfixName)
        {
            try
            {
                var type = AccessTools.TypeByName(typeName);
                if (type == null) { LilyModCore.Log?.Warning($"[LILY-NANI] Type not found: {typeName}"); return; }
                var method = paramTypes != null
                    ? AccessTools.Method(type, methodName, paramTypes)
                    : AccessTools.Method(type, methodName);
                if (method == null) { LilyModCore.Log?.Warning($"[LILY-NANI] Method not found: {typeName}.{methodName}"); return; }

                var prefix = prefixName != null ? new HarmonyMethod(typeof(NaninovelPatch), prefixName) : null;
                var postfix = postfixName != null ? new HarmonyMethod(typeof(NaninovelPatch), postfixName) : null;
                harmony.Patch(method, prefix: prefix, postfix: postfix);
                LilyModCore.Log?.Msg($"[LILY-NANI] Hooked {typeName}.{methodName}");
            }
            catch (Exception ex)
            {
                LilyModCore.Log?.Warning($"[LILY-NANI] Failed hooking {typeName}.{methodName}: {ex.Message}");
            }
        }

        private static void PatchPrintTextAsync(HarmonyLib.Harmony harmony)
        {
            try
            {
                var type = AccessTools.TypeByName("Il2CppNaninovel.Commands.PrintText");
                if (type == null) return;
                var method = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                    .FirstOrDefault(m => m.Name == "PrintTextAsync" && m.GetParameters().Length == 4
                        && m.GetParameters()[0].ParameterType == typeof(string)
                        && m.GetParameters()[3].ParameterType == typeof(string));
                if (method == null)
                {
                    LilyModCore.Log?.Warning("[LILY-NANI] PrintText.PrintTextAsync(4) not found");
                    return;
                }
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(NaninovelPatch), nameof(PrintTextAsyncPrefix)));
                LilyModCore.Log?.Msg("[LILY-NANI] Hooked PrintText.PrintTextAsync");
            }
            catch (Exception ex)
            {
                LilyModCore.Log?.Warning($"[LILY-NANI] Failed hooking PrintTextAsync: {ex.Message}");
            }
        }

        private static void PatchChoiceHandler(HarmonyLib.Harmony harmony)
        {
            try
            {
                var type = AccessTools.TypeByName("Il2CppNaninovel.UI.ChoiceHandlerPanel");
                var method = type?.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                    .FirstOrDefault(m => m.Name == "AddChoiceButton" && m.GetParameters().Length >= 1);
                if (method == null) return;
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(NaninovelPatch), nameof(AddChoiceButtonPrefix)));
                LilyModCore.Log?.Msg("[LILY-NANI] Hooked ChoiceHandlerPanel.AddChoiceButton");
            }
            catch (Exception ex)
            {
                LilyModCore.Log?.Warning($"[LILY-NANI] Failed hooking AddChoiceButton: {ex.Message}");
            }
        }

        private static void LoadScriptPrefix(string name)
        {
            try
            {
                if (string.IsNullOrEmpty(name)) return;
                LilytransStore.PreloadScenario(name);
                LilyModCore.Log?.Msg($"[LILY-NANI] Preload script='{name}'");
            }
            catch (Exception ex)
            {
                LilyModCore.Log?.Warning($"[LILY-NANI] LoadScriptPrefix error: {ex.Message}");
            }
        }

        private static void PrintTextAsyncPrefix(Il2CppNaninovel.Commands.PrintText __instance, ref string text, ref string speaker)
        {
            try
            {
                if (!string.IsNullOrEmpty(text))
                {
                    ReadPlaybackSpot(__instance, out var scriptName, out var lineIndex, out var inlineIndex);
                    var playerName = GetPlayerNameSafe();
                    if (LilytransStore.TryTranslateScenario(scriptName, lineIndex, inlineIndex, text, playerName, out var ko))
                    {
                        text = ko;
                        if (_naniLogCount < LilytransStore.Config.MaxDebugLogs)
                        {
                            _naniLogCount++;
                            LilyModCore.Log?.Msg($"[LILY-NANI] [{scriptName}:{lineIndex}:{inlineIndex}] -> {ko}");
                        }
                    }
                }

                if (!string.IsNullOrEmpty(speaker) && LilytransStore.TryTranslateName(speaker, out var speakerKo))
                    speaker = speakerKo;
            }
            catch (Exception ex)
            {
                LilyModCore.Log?.Warning($"[LILY-NANI] PrintTextAsyncPrefix error: {ex.Message}");
            }
        }

        private static void BacklogAddMessagePrefix(ref string messageText, ref string actorId,
            Il2CppSystem.Nullable<Il2CppNaninovel.PlaybackSpot> rollbackSpot)
        {
            try
            {
                if (!string.IsNullOrEmpty(messageText) && !LilytransStore.ContainsHangul(messageText)
                    && rollbackSpot != null && rollbackSpot.HasValue)
                {
                    var spot = rollbackSpot.Value;
                    var playerName = GetPlayerNameSafe();
                    if (LilytransStore.TryTranslateScenario(spot.ScriptName, spot.LineIndex, spot.InlineIndex,
                        messageText, playerName, out var ko))
                    {
                        messageText = ko;
                    }
                }

                if (!string.IsNullOrEmpty(actorId) && LilytransStore.TryTranslateName(actorId, out var aKo))
                    actorId = aKo;
            }
            catch (Exception ex)
            {
                LilyModCore.Log?.Warning($"[LILY-NANI] BacklogAddMessagePrefix error: {ex.Message}");
            }
        }

        private static void GetDisplayNamePostfix(ref string __result)
        {
            try
            {
                if (!string.IsNullOrEmpty(__result) && LilytransStore.TryTranslateName(__result, out var ko))
                    __result = ko;
            }
            catch { }
        }

        private static void SetAuthorNameTextPrefix(ref string text)
        {
            try
            {
                if (!string.IsNullOrEmpty(text) && LilytransStore.TryTranslateName(text, out var ko))
                    text = ko;
            }
            catch { }
        }

        private static void AddChoiceButtonPrefix(object __0)
        {
            try
            {
                if (__0 == null) return;
                var prop = __0.GetType().GetProperty("Summary", BindingFlags.Public | BindingFlags.Instance);
                if (prop == null || !prop.CanRead || !prop.CanWrite) return;
                var summary = prop.GetValue(__0) as string;
                if (!string.IsNullOrEmpty(summary) && LilytransStore.TryTranslateUi(summary, out var ko))
                    prop.SetValue(__0, ko);
            }
            catch { }
        }

        private static void ReadPlaybackSpot(object command, out string scriptName, out int lineIndex, out int inlineIndex)
        {
            scriptName = "";
            lineIndex = -1;
            inlineIndex = -1;
            if (command == null) return;
            try
            {
                if (command is Il2CppNaninovel.Commands.PrintText pt)
                {
                    var spot = pt.PlaybackSpot;
                    scriptName = spot.ScriptName ?? "";
                    lineIndex = spot.LineIndex;
                    inlineIndex = spot.InlineIndex;
                    return;
                }
            }
            catch { }

            try
            {
                var spotProp = command.GetType().GetProperty("PlaybackSpot", BindingFlags.Public | BindingFlags.Instance);
                var spotObj = spotProp?.GetValue(command);
                if (spotObj == null) return;
                var t = spotObj.GetType();
                scriptName = t.GetProperty("ScriptName")?.GetValue(spotObj) as string ?? "";
                lineIndex = (int)(t.GetProperty("LineIndex")?.GetValue(spotObj) ?? -1);
                inlineIndex = (int)(t.GetProperty("InlineIndex")?.GetValue(spotObj) ?? -1);
            }
            catch { }
        }

        internal static string GetCachedPlayerName() => _cachedPlayerName ?? "";

        private static string GetPlayerNameSafe()
        {
            if (_cachedPlayerName != null && (DateTime.UtcNow - _lastPlayerNameCheck).TotalSeconds < 5)
                return _cachedPlayerName;

            _lastPlayerNameCheck = DateTime.UtcNow;
            try
            {
                var udmType = AccessTools.TypeByName("Il2Cpp.UserDataModel");
                var instProp = udmType?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static);
                var inst = instProp?.GetValue(null);
                if (inst != null)
                {
                    var nameProp = udmType.GetProperty("PlayerName", BindingFlags.Public | BindingFlags.Instance)
                                ?? udmType.GetProperty("UserName", BindingFlags.Public | BindingFlags.Instance);
                    var val = nameProp?.GetValue(inst) as string;
                    if (!string.IsNullOrEmpty(val))
                    {
                        _cachedPlayerName = val;
                        return _cachedPlayerName;
                    }
                }
            }
            catch { }

            return _cachedPlayerName ?? "";
        }
    }

    public static class NetworkApiPatch
    {
        private static int _apiLogCount;

        public static void Apply(HarmonyLib.Harmony harmony)
        {
            try
            {
                var nmType = AccessTools.TypeByName("Il2Cpp.NetworkManager");
                if (nmType == null)
                {
                    LilyModCore.Log?.Warning("[LILY-API] Il2Cpp.NetworkManager not found");
                    return;
                }

                var actionStrType = typeof(Il2CppSystem.Action<string>);
                var targets = nmType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                    .Where(m => m.Name == "GetDataFromServerCorotine"
                        && m.GetParameters().Any(p => p.Name == "url" && p.ParameterType == typeof(string))
                        && m.GetParameters().Any(p => p.Name == "onSuccess" && p.ParameterType == actionStrType))
                    .ToList();

                var prefix = new HarmonyMethod(typeof(NetworkApiPatch), nameof(GetDataCorotinePrefix));
                foreach (var method in targets)
                {
                    try
                    {
                        harmony.Patch(method, prefix: prefix);
                        LilyModCore.Log?.Msg($"[LILY-API] Hooked {nmType.Name}.{method.Name}({method.GetParameters().Length})");
                    }
                    catch (Exception ex)
                    {
                        LilyModCore.Log?.Warning($"[LILY-API] Failed hooking {method.Name}: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                LilyModCore.Log?.Warning($"[LILY-API] Apply failed: {ex.Message}");
            }
        }

        private static string ExtractEndpoint(string url)
        {
            if (string.IsNullOrEmpty(url)) return "";
            try
            {
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
                {
                    string path = uri.AbsolutePath.TrimEnd('/');
                    // Handle paths like /api/quest_detail or /quest_detail -> last segment "/quest_detail"
                    int lastSlash = path.LastIndexOf('/');
                    return lastSlash >= 0 ? path.Substring(lastSlash) : "/" + path;
                }
            }
            catch { }
            int q = url.IndexOf('?');
            string clean = (q >= 0 ? url.Substring(0, q) : url).TrimEnd('/');
            int ls = clean.LastIndexOf('/');
            return ls >= 0 ? clean.Substring(ls) : "/" + clean;
        }

        private static bool IsBlockedEndpoint(string ep)
        {
            if (string.IsNullOrEmpty(ep)) return true;
            // Keep auth/session and character-save integrity endpoints strictly untouched.
            return ep.IndexOf("character_data", StringComparison.OrdinalIgnoreCase) >= 0
                || ep.IndexOf("VerifyCharData", StringComparison.OrdinalIgnoreCase) >= 0
                || (ep.IndexOf("login", StringComparison.OrdinalIgnoreCase) >= 0 && ep.IndexOf("loginpass", StringComparison.OrdinalIgnoreCase) < 0)
                || ep.IndexOf("create_session", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsTranslationBlockedEndpoint(string ep)
        {
            return ep.Equals("/user_chars", StringComparison.OrdinalIgnoreCase);
        }

        private static void GetDataCorotinePrefix(string url, Il2CppSystem.Collections.Generic.Dictionary<string, string> param, ref Il2CppSystem.Action<string> onSuccess)
        {
            try
            {
                if (onSuccess == null || string.IsNullOrEmpty(url)) return;
                string ep = ExtractEndpoint(url);
                if (IsBlockedEndpoint(ep)) return;

                bool shouldTranslate = !IsTranslationBlockedEndpoint(ep) && LilytransStore.ShouldTranslateApi(ep);
                bool shouldCapture = AuthCapture.IsGameRequest(url) && AuthCapture.ShouldCapture(ep);
                if (!shouldTranslate && !shouldCapture) return;

                System.Collections.Generic.Dictionary<string,string> captureSelectors = null;
                if (shouldCapture)
                {
                    try { captureSelectors = AuthCapture.ReadSelectors(url, param); }
                    catch { shouldCapture = false; LilyModCore.Log?.Warning("[LILY-CAPTURE] Invalid request selector; capture skipped"); }
                }
                var original = onSuccess;
                Il2CppSystem.Action<string> wrapped = new Action<string>(resp =>
                {
                    string finalResp = resp;
                    try
                    {
                        if (!string.IsNullOrEmpty(resp))
                        {
                            // 1. Capture raw server JSON BEFORE translation (read-only, sanitized async)
                            if (shouldCapture)
                            {
                                AuthCapture.RecordRawResponseAsync(ep, resp, captureSelectors);
                            }

                            // 2. Apply API JSON translation
                            if (shouldTranslate)
                            {
                                finalResp = LilytransStore.TranslateApiJson(ep, resp) ?? resp;
                                if (!ReferenceEquals(finalResp, resp) && finalResp != resp && _apiLogCount < LilytransStore.Config.MaxDebugLogs)
                                {
                                    _apiLogCount++;
                                    LilyModCore.Log?.Msg($"[LILY-API #{_apiLogCount}] Translated endpoint '{ep}' ({resp.Length} -> {finalResp.Length} chars)");
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        LilyModCore.Log?.Warning($"[LILY-API] Callback processing failed for '{ep}': {ex.Message}");
                    }
                    original.Invoke(finalResp);
                });
                onSuccess = wrapped;
            }
            catch (Exception ex)
            {
                LilyModCore.Log?.Warning($"[LILY-API] Callback wrap failed for '{url}', leaving untouched: {ex.Message}");
            }
        }
    }
}
