using System;
using HarmonyLib;
using UnityEngine.ResourceManagement;
using UnityEngine.ResourceManagement.ResourceProviders;

namespace LilyMod
{
    /// <summary>
    /// Mitigates Addressables AssetBundle hangs and Curl error 56 disconnects:
    /// Lilianze ships catalog AssetBundleRequestOptions with m_Timeout=0 (infinite)
    /// and m_RetryCount=0, plus m_maxConcurrentWebRequests=15.
    /// </summary>
    public static class NetworkStabilityPatch
    {
        private static int _timeoutPatchCount;
        private static int _retryPatchCount;

        public static void Apply(HarmonyLib.Harmony harmony)
        {
            try
            {
                var cfg = LilytransStore.Config;
                if (!cfg.EnableNetworkStabilityPatch)
                {
                    LilyModCore.Log?.Msg("[LILY-NET] NetworkStabilityPatch disabled by config.");
                    return;
                }

                var optType = typeof(AssetBundleRequestOptions);
                var getTimeout = AccessTools.Method(optType, "get_Timeout");
                if (getTimeout != null)
                {
                    harmony.Patch(getTimeout, postfix: new HarmonyMethod(typeof(NetworkStabilityPatch), nameof(GetTimeoutPostfix)));
                    LilyModCore.Log?.Msg($"[LILY-NET] Hooked AssetBundleRequestOptions.get_Timeout (floor={cfg.AssetBundleTimeoutSeconds}s)");
                }

                var getRetry = AccessTools.Method(optType, "get_RetryCount");
                if (getRetry != null)
                {
                    harmony.Patch(getRetry, postfix: new HarmonyMethod(typeof(NetworkStabilityPatch), nameof(GetRetryCountPostfix)));
                    LilyModCore.Log?.Msg($"[LILY-NET] Hooked AssetBundleRequestOptions.get_RetryCount (floor={cfg.AssetBundleRetryCount})");
                }

                var setMax = AccessTools.Method(typeof(WebRequestQueue), "SetMaxConcurrentRequests", new[] { typeof(int) });
                if (setMax != null)
                {
                    harmony.Patch(setMax, prefix: new HarmonyMethod(typeof(NetworkStabilityPatch), nameof(SetMaxConcurrentPrefix)));
                    LilyModCore.Log?.Msg($"[LILY-NET] Hooked WebRequestQueue.SetMaxConcurrentRequests (cap={cfg.MaxConcurrentWebRequests})");
                }

                if (cfg.MaxConcurrentWebRequests > 0)
                {
                    try
                    {
                        WebRequestQueue.SetMaxConcurrentRequests(cfg.MaxConcurrentWebRequests);
                    }
                    catch (Exception ex)
                    {
                        LilyModCore.Log?.Warning($"[LILY-NET] Initial SetMaxConcurrentRequests skipped: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                LilyModCore.Log?.Warning($"[LILY-NET] Apply failed: {ex.Message}");
            }
        }

        private static void GetTimeoutPostfix(ref int __result)
        {
            int target = LilytransStore.Config.AssetBundleTimeoutSeconds;
            if (target > 0 && __result <= 0)
            {
                __result = target;
                if (_timeoutPatchCount < 5)
                {
                    _timeoutPatchCount++;
                    LilyModCore.Log?.Msg($"[LILY-NET] Applied AssetBundle timeout={target}s (replacing infinite 0)");
                }
            }
        }

        private static void GetRetryCountPostfix(ref int __result)
        {
            int target = LilytransStore.Config.AssetBundleRetryCount;
            if (target > 0 && __result < target)
            {
                __result = target;
                if (_retryPatchCount < 5)
                {
                    _retryPatchCount++;
                    LilyModCore.Log?.Msg($"[LILY-NET] Applied AssetBundle retryCount={target}");
                }
            }
        }

        private static void SetMaxConcurrentPrefix(ref int maxRequests)
        {
            int cap = LilytransStore.Config.MaxConcurrentWebRequests;
            if (cap > 0 && maxRequests > cap)
            {
                LilyModCore.Log?.Msg($"[LILY-NET] Clamped WebRequestQueue.MaxConcurrentRequests {maxRequests} -> {cap}");
                maxRequests = cap;
            }
        }
    }
}
