# LilyMod Android 0.6.6

This source build adds time-limited gacha GPU measurement. Open the gacha list once during capture. The device replays cached PNGs through the same Unity GPU readback as the live display, including entries with no published translation. The crawler verifies the original files before import. See the [capture workflow](../../tools/crawler/README_HYBRID.md). The patcher channel is separately versioned.

For a regular installation use [KoPatcher 2.1.1](https://github.com/kekwkekw/kopatcher/releases/tag/kopatcher-v2.1.1) with the single arm64 APK of LilyAnge 1.6.131 (204). The [signed stable channel](https://github.com/kekwkekw/kopatcher/blob/main/channels/stable/lilyange-r18.json) selects the mod bundle. After starting the game, return to the patcher to see the last initialization and sync status. The local receipt contains the build job, runtime module ID, version, initialization result and sync state. Version 0.6.5 includes the 0.6.4 scoped image and backlog fixes.

### Developer build

Requires the .NET 10 SDK, Python 3.10+ on PATH as `python`, LemonLoader v0.7.4 Android loader assemblies, and the game's generated IL2CPP interop assemblies. Game/loader binaries are not included.

```powershell
dotnet build LilyMod.Android.csproj -c Release -p:LemonNet6=<loader-net6-directory> -p:InteropDir=<generated-interop-directory>
```

The result is `bin/Release/net10.0/LilyMod.dll`. Back up the installed DLL/config before replacing `MelonLoader/Mods/LilyMod.dll` in the modded game's external files directory while the app is stopped.

For online updates, `UserData/LilyMod/config.json` should use `CdnBaseUrl=https://raw.githubusercontent.com/kekwkekw/lilyange-ko/main`. An existing `UserData/LilyMod/cdn/` directory is an intentional local override; archive it outside that path when restoring normal CDN operation. Cached translations remain usable on a network failure.

### Data and update behavior

Build from a full checkout. The build runs `src/build_seed.py` against the checked-out `manifest.json`, core dictionaries and scenario files. The DLL includes this verified offline snapshot. Rebuilding the same code with a newer CDN snapshot can change its hash. Preserve the original artifact when a particular binary hash is required.

The mod checks for updates at startup and every 20 minutes while running. It activates core data and images independently, reuses verified cache files and keeps a previous generation for recovery. A valid local `cdn/` override disables remote sync. `translation-status.json` under `UserData/LilyMod/` records the running version and sync status. `src/gacha_titles.json` only supplements the two pre-update dictionary hashes recorded in that file. Subsequent dictionaries take precedence, including removals.

The release handles `G_PlayerName` and updates the writable choice summary. Capture is off by default. Developer capture also requires a future `CaptureUntilUtc` time within eight hours of loading the configuration.

### Presentation bundles

Version 0.6.3 also reads the independently hashed gacha, news and fortune files in `manifest.files`. The client stores each approved file in its own active generation. These files arrive over the CDN on first sync. The offline snapshot supplies core text and scenarios, including the download confirmation with its dynamic file size.

Edit the data under `authoring/ko/display/` and rebuild the CDN. Match gacha overlays to a known artwork revision. The WebView translator targets in-game notice pages and requires a matching article. Keep the fortune bundle disabled until its specific in-game animation has been checked. No executable script is distributed through the presentation files.

### Earlier releases

0.5.11 separates newly published CDN files from stale shared-cache responses by adding a run nonce to the manifest request and the expected SHA-256 to catalog and payload requests. 0.5.13 also covers the game's `LoadTexture(GameObject, url, Action, dummyPath)` image path and falls back from revision-suffixed image URLs (for example `?2606161000`) to the canonical URL catalog key. Exact revision-specific entries still take precedence. Existing endpoint/path mappings, response hash checks, and scenario source guards remain in effect.

UI templates may opt in to translating captured labels with `translate_captures: [0]`, where zero refers to `{0}` / regex group 1. The unlock templates use this for known story and quest titles. The runtime resolves exact registered labels and unambiguous numeric title rules without recursively applying label templates. Unknown, withheld, or conflicting titles retain the original whole message. Older clients ignore this optional field, so the captured-title fix requires the rebuilt `LilyMod.dll` as well as the regenerated CDN templates.

Run the isolated runtime regression checks with the .NET 10 SDK:

```powershell
dotnet run --project ../../tools/runtime_ui_tests/RuntimeUiTests.csproj -- <repository-or-generated-cdn-root> <result-json>
```

The harness compiles the production cache source with logging/image host stubs. It does not replace an Android game smoke test.

0.5.14 preserves the original quest panel `ButtonShape` hit geometry when replacing sprites. 0.5.15 adds CDN-backed translation of the DMM inquiry landing Activity and RawImage inspection. Inquiry translation uses an embedded dex bridge and raw JNI because generic AndroidJavaObject methods are unavailable in this game IL2CPP build. It only translates the observed landing page, skips input/form pages and does not send inquiries or change link actions.

The prebuilt bridge is embedded automatically. To rebuild it after Java source changes:

```powershell
../../tools/build_native_ui.ps1 -JdkHome <jdk-directory> -AndroidJar <android.jar> -D8Jar <d8.jar>
```

See `docs/RESIDUAL_COMPLETION_20261202_KO.md` for the 12-group completion and remaining boundaries.

0.5.16 introduced up to three retries at 30-second intervals for incomplete startup syncs. Shutdown cancels pending work.
