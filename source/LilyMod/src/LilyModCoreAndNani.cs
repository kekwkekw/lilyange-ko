using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using MelonLoader;

[assembly: MelonInfo(typeof(LilyMod.LilyModCore), "LilyMod", LilyMod.LilyModCore.ModVersion, "LilyAndroid")]
[assembly: MelonGame]

namespace LilyMod
{
    public class LilyModCore : MelonMod
    {
        internal const string ModVersion="0.7.5";
        internal static MelonLogger.Instance Log;
        private int _frameCounter;
        private int _configPollCounter;
        private int _pruneCounter;

        public override void OnInitializeMelon()
        {
            Log = LoggerInstance;
            try
            {
                LilytransStore.Initialize(LoggerInstance);
                RuntimeModules.Start("network",3,NetworkStabilityPatch.Apply,LilytransStore.Config.EnableNetworkStabilityPatch);
                RuntimeModules.Start("story-background",12,StoryBackground.Apply,LilytransStore.Config.EnableNetworkStabilityPatch);
                RuntimeModules.Start("portraits",2,PortraitRequests.Apply,LilytransStore.Config.EnableNetworkStabilityPatch);
                RuntimeModules.Start("font",2,FontPatch.Apply);
                RuntimeModules.Start("ui",6,UiTextPatch.Apply,required:["Text.set_text","TMP_Text.set_text","Text.OnEnable","TextMeshProUGUI.OnEnable"]);
                RuntimeModules.Start("native",1,NativeUiPatch.Apply);
                RuntimeModules.Start("images",6,ImagePatch.Apply,required:["ButtonShape.IsRaycastLocationValid","Image.set_sprite"]);
                RuntimeModules.Start("image-url",1,ImagePatch.ApplyUrlHooks);
                RuntimeModules.Start("gacha",3,Display.ApplyGacha);
                RuntimeModules.Start("news",5,Display.ApplyNews);
                RuntimeModules.Start("fortune",1,Display.ApplyFortune);
                RuntimeModules.Start("dialogue",11,DialogueVisualPatch.Apply,
                    required:["RevealableTextPrinterPanel.Start","RevealableTextPrinterPanel.SetWindowAlpha","RevealableTextPrinterPanel.OnAuthorChanged"]);
                RuntimeModules.Start("story",4,NaninovelPatch.Apply,required:["PrintText.PrintTextAsync"]);
                RuntimeModules.Start("story-views",10,StoryViews.Apply,required:["RevealableTextPrinterPanel.set_PrintedText","RevealableTextPrinterPanel.SetAuthorNameText","BacklogMessage.Initialize","ChoiceHandlerButton.Initialize"]);
                RuntimeModules.Start("dialogue-settings",6,SettingsPanel.Apply);
                RuntimeModules.Start("settings-focus",1,SettingsPanel.WatchFocus);
                RuntimeModules.Start("settings-return",1,SettingsPanel.GuardHomeReturn);
                RuntimeModules.Start("tmp-days",1,UiTextPatch.ApplyDays);
                FieldHooks.Start();
                RuntimeModules.Start("api",1,NetworkApiPatch.Apply);
                RuntimeModules.Save();
                if (LilytransStore.Config.TargetFrameRate > 0)
                    UnityEngine.Application.targetFrameRate = LilytransStore.Config.TargetFrameRate;
                if (LilytransStore.Config.EnableAuthCapture)
                    Log.Msg($"[LILY-CAPTURE] Sanitized auth capture ENABLED (mode={LilytransStore.Config.CaptureMode}) -> {AuthCapture.CaptureDir}");
                Log.Msg($"[LILY] Initialization complete (v{ModVersion}).");
                NativeUiPatch.Initialized(true);
            }
            catch (Exception ex)
            {
                NativeUiPatch.Initialized(false);
                Log.Error($"[LILY] OnInitializeMelon failed: {ex}");
            }
        }

        public override void OnDeinitializeMelon()
        {
            LilytransStore.StopBackgroundSync();
            SettingsPanel.Stop();
            PortraitRequests.Clear();
            StoryBackground.Clear();
            ImagePatch.ReleasePins();
            StoryViews.Clear();
            RuntimeModules.Stop();
        }

        public override void OnSceneWasLoaded(int buildIndex, string sceneName)
        {
            try
            {
                UiTextPatch.Prune();
                DialogueVisualPatch.Prune();
                ImagePatch.PruneSources();
                FontPatch.EnsureKoreanFontInitialized();
            }
            catch (Exception ex)
            {
                Log?.Warning($"[LILY] OnSceneWasLoaded font init error: {ex.Message}");
            }
        }

        public override void OnUpdate()
        {
            try { PortraitRequests.Tick(); } catch(Exception e){ RuntimeModules.Fault("portraits",e); }
            NativeUiPatch.TickReceipt();
            try { SettingsPanel.Tick(); } catch(Exception e){ RuntimeModules.Fault("dialogue-settings",e); }
            bool uiReload=LilytransStore.PendingUiReload;
            if(uiReload)LilytransStore.PendingUiReload=false;
            try { StoryViews.Tick(uiReload); } catch(Exception e){ RuntimeModules.Fault("story-views",e); }
            try { Display.Tick(); } catch (Exception e) { RuntimeModules.Fault("display",e); }
            try { ImagePatch.FlushScoped(); } catch (Exception e) { RuntimeModules.Fault("images",e); }
            if(uiReload) {
                try {UiTextPatch.RefreshLabels();}catch(Exception e){Log?.Warning("[LILY] refresh: "+e.GetType().Name);}
            }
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
                    LilytransStore.ActivatePendingImages(ImagePatch.RefreshCatalogImages, ImagePatch.DropCatalog);
                }
                catch (Exception ex) { Log?.Warning($"[LILY] Hot image reload failed: {ex.Message}"); }
                return;
            }
            if (++_pruneCounter>=1800) {
                _pruneCounter=0;
                try { UiTextPatch.Prune();
                DialogueVisualPatch.Prune();
                ImagePatch.PruneSources(); StoryViews.Prune(); } catch (Exception e) { RuntimeModules.Fault("prune",e); }
            }
            _configPollCounter++;
            if (_configPollCounter >= 120)
            {
                _configPollCounter = 0;
                RuntimeModules.Save();
                LilytransStore.TickSync();
                try{LilytransStore.PreviewRefresh();}catch{}
                if (LilytransStore.Config.EnableDebugLog) UiInspection.PollRequest();
                if (!SettingsPanel.Editing && LilytransStore.TryReloadConfigIfChanged())
                {
                    if (LilytransStore.Config.TargetFrameRate > 0)
                        UnityEngine.Application.targetFrameRate = LilytransStore.Config.TargetFrameRate;
                    SettingsPanel.Reloaded();
                    LegacyTypography.ForgetMisses();
                    LilytransStore.PendingUiReload=true;
                    DialogueVisualPatch.ApplyAllTracked();
                    Log?.Msg($"[LILY] Hot-reloaded config.json (EnableAuthCapture={LilytransStore.Config.EnableAuthCapture}) and refreshed dialogue visuals.");
                }
            }
            _frameCounter++;
            if (_frameCounter >= 60)
            {
                _frameCounter = 0;
                try {
                    FontPatch.EnsureKoreanFontInitialized();
                    LegacyTypography.CheckFonts();
                } catch (Exception ex) { RuntimeModules.Fault("font-health",ex); }
            }
        }
    }

    public static class NaninovelPatch
    {
        private static string _cachedPlayerName;


        public static void Apply(HarmonyLib.Harmony harmony)
        {
            PatchSafe(harmony, "Il2CppNaninovel.ScriptManager", "LoadScriptAsync",
                new[] { typeof(string) }, nameof(LoadScriptPrefix), null);

            PatchPrintTextAsync(harmony);

            PatchSafe(harmony, "Il2Cpp.UserDataModel", "set_name",
                new[] { typeof(string) }, nameof(UserDataSetNamePrefix), null);

            PatchSafe(harmony, "Il2CppNaninovel.CustomVariableManager", "SetVariableValue",
                new[] { typeof(string), typeof(string) }, nameof(CustomVarSetPrefix), null);
        }

        private static void UserDataSetNamePrefix(string __0)
        {
            UpdatePlayer(__0);
        }

        private static void UpdatePlayer(string name)
        {
            var next=name?.Trim() ?? "";
            if(next==_cachedPlayerName)return;
            _cachedPlayerName=next;
            LilytransStore.PendingUiReload=true;
        }

        private static void CustomVarSetPrefix(string __0,string __1)
        {
            if(string.IsNullOrWhiteSpace(__1))return;
            if(__0 is "G_PlayerName" or "playerName" or "player_name" or "PlayerName" or "user_name" or "userName")
                UpdatePlayer(__1);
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
                RuntimeModules.Miss(methodName,ex);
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

        private static void PrintTextAsyncPrefix(Il2CppNaninovel.Commands.PrintText __instance, ref string text)
        {
            try
            {
                ReadPlaybackSpot(__instance, out var script, out int line, out int inline);
                string player=GetPlayerNameSafe(),template=null;
                // A literal character name and a player variable can expand to
                // the same string. Read the authored parameter only on collision.
                if(!string.IsNullOrEmpty(player) && !string.IsNullOrEmpty(text) &&
                    text.IndexOf(player,StringComparison.Ordinal)!=text.LastIndexOf(player,StringComparison.Ordinal)) {
                    try {
                        var parameter=__instance.Text;
                        if(parameter!=null && parameter.DynamicValue)template=parameter.DynamicValueText;
                    }catch(Exception e){RuntimeModules.Fault("story-parameter",e);}
                }
                StoryViews.Begin(new StorySpot(script,line,inline),text,template);
                if (!StoryViews.PanelHook && !LilytransStore.OriginalUi &&
                    LilytransStore.TryTranslateScenario(script,line,inline,text,player,template,out var ko))
                    text=ko;
            } catch(Exception e){RuntimeModules.Fault("story",e);}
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

        private static string GetPlayerNameSafe() => GetCachedPlayerName();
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
                        RuntimeModules.Miss(method.Name,ex);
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
                if (onSuccess == null || string.IsNullOrEmpty(url) || !AuthCapture.IsGameRequest(url)) return;
                string ep = ExtractEndpoint(url);
                if (IsBlockedEndpoint(ep)) return;

                bool shouldTranslate = !IsTranslationBlockedEndpoint(ep) && LilytransStore.ShouldTranslateApi(ep);
                bool shouldCapture = AuthCapture.ShouldCapture(ep);
                bool observeGacha = ep == "/gacha_index" && Display.CaptureGpu;
                if (!shouldTranslate && !shouldCapture && !observeGacha) return;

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
                            if (observeGacha) Display.ReadGachaSlots(resp);
                            // 1. Capture raw server JSON BEFORE translation (read-only, sanitized async)
                            if (shouldCapture)
                            {
                                AuthCapture.RecordRawResponseAsync(ep, resp, captureSelectors);
                            }

                            // Index display translations without rewriting the model.
                            if (shouldTranslate)
                            {
                                finalResp = LilytransStore.PrepareDisplayJson(ep, resp) ?? resp;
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
