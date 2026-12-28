# LilyMod for Android

[Installation and updates](../../README.md) · [Latest release](https://github.com/kekwkekw/lilyange-ko/releases/latest) · [License scope](../../docs/LICENSING_KO.md)

LilyMod runs on Android arm64. KoPatcher selects the install bundle from the
[signed stable channel](https://github.com/kekwkekw/kopatcher/blob/main/channels/stable/lilyange-r18.json).
The device-local receipt records the build job, module ID, version, initialization result and translation sync state.

## Runtime notes

Version 0.7.7 displays Korean main quest chapter titles without clipping in the legacy QuestNamber label.
The supported baseline is 0.7.7. Chapter titles use the standard UI dictionary and UI rules.
Version 0.7.6 retries interrupted transfers once per file, keeps scenario retries independent of image retries
and reports sync issues in the translation tab. Cached translations stay available during network changes.
Version 0.7.5 added sprite geometry matching and separately cached gacha plates.
Version 0.7.4 guards reused portrait cells and improves contextual UI and image translation.
Version 0.7.3 reloads released Korean fonts, retries translation tab creation,
and skips retired character portrait requests. With a populated story model
the list can open while the last background image is still loading.

Home and story settings now include a translation tab. The printer preserves
translated fragments when the game rewrites a line to append a line break.

LilyMod.dll embeds the Unity Android bundle with unmodified Resource Han Rounded KR 0.990
Medium and Bold and Noto Sans KR Regular. It materializes the verified bundle, notice and
rounded font OFL under UserData/LilyMod/cache/fontpacks/<bundle SHA-256>/ on demand.
For new releases after 0.7.6, use the [packaging tool](../../docs/PACKAGING_KO.md).
The existing NotoSansKR-OFL.txt entry carries the combined license notices for LilyMod and both fonts.
The source archive retains each notice separately. Keep the three KoPatcher paths unchanged.
Loose files from earlier trials are left intact. Missing or invalid files use the Korean fallback.
LegacyFontMode supports auto (default, by role), bold (700), medium (500) and regular
(Noto Sans KR 400). The lightest option is labelled 얇게. Existing classic configs
retain the original fallback. Unknown values use classic. Only eligible Korean
MPLUS Rounded UI labels change. TMP keeps the existing SDF face.
runtime-status.json reports registration, local dictionary generation, and font availability.
It carries no label content. translation-status.json and the patcher receipt remain independent.
A registered hook still needs on-device testing. The UI owns only the translations it applied.
For a reversible display trial leave EnableApiTranslation and EnableUiTranslation on.
Set DisplayLanguage in the existing config.json to "ja" or "ko" (default). The game polls
the file every 120 updates. Active UI.Text and TextMeshProUGUI labels refresh on the next update.
In both languages, the game receives the original server response and URL image
callbacks receive the original texture. Known fields are matched at display time.
No Korean-to-Japanese reverse lookup is used. An English, decorative or numeric
label can look identical in either mode. A reused screen without a known context
may use a shared Korean wording. A legacy Korean-only record without a source
requires fresh game data. Never clear user data to change language.
The setting also controls sprites, raw images, scoped art, letter groups, gacha
overlays, fortune pages and the notice bridge. Open Android inquiry pages again
after changing language. The translation settings control stays accessible in Korean.
Install the mod through KoPatcher. The game checks the translation CDN separately.

## Story and settings

Choose 번역 in either Home settings or the
Naninovel sound/text menu. 표시 and 대화창 share one draft. Use the pink
action inside the tab to preview, apply for the current session or save.
The game OK button closes the original menu and discards unconfirmed changes.
Leaving the tab cancels previews. 기본 restores game-controlled opacity.
Version 0.7.2 reapplies a window override after the game's opacity update
and synchronizes text colors after speaker changes. 자동 uses the opacity of
each panel independently, with readability styling up to and including 85%
by default. 항상 also styles opaque windows. 끄기 uses native text styling.
The game slider and unrelated config keys are preserved.
The original Android launcher and dialog remain available as a fallback if
the game layout cannot be mounted. No additional loose assets are required.
Rebuild the bundled classes.dex using tools/build_native_ui.ps1 after Java changes.

The printer uses the original spot, player substitution and source guard. Late
refreshes wait for reveal completion and only update the same turn and text.
Choice and backlog labels are presentation-only. Inspect story, story-views and
dialogue-settings in runtime-status.json before checking real touch and playback.
Set LILY_STORY_FIXTURES to a folder with dialogue.jsonl and choices.jsonl from the
crawler for optional offline replay. Each row needs script, line_index, inline_index,
text and speaker. Results are written next to the test repository in story-replay.json.

To replay locally, use the repository root, the two-font directory, an output JSON file and
one or more directories of sanitized captures for endpoints with translation rules.
Replay uses synthetic hierarchy hints for ambiguous fields. Check the actual game
screens separately to confirm that their hierarchy selects the intended wording.

```powershell
dotnet run --project tools/runtime_presentation_tests -c Release -- <repo> <fonts> <report.json> <captures-dir> <more-captures-dir>
```

This test compares the existing API translator and the new presentation path in memory.
The report contains aggregate counts and source paths. Never package the capture files.

## Prior 0.6.6 behavior

This source build adds time-limited gacha GPU measurement. Open the gacha list once during capture. The device replays cached PNGs through the same Unity GPU readback as the live display, including entries with no published translation. The crawler verifies the original files before import. See the [capture workflow](../../tools/crawler/README_HYBRID.md). The patcher channel is separately versioned.

Version 0.6.5 includes the 0.6.4 scoped image and backlog fixes.

## Developer build

Requires the .NET 10 SDK, Python 3.10+ on PATH as `python`, LemonLoader v0.7.4 Android loader assemblies, and the game's generated IL2CPP interop assemblies. Game/loader binaries are not included.

```powershell
# From the repository root, set LEMON_NET6 and INTEROP_DIR to your local directories.
Set-Location source/LilyMod
dotnet build LilyMod.Android.csproj -c Release "-p:LemonNet6=$env:LEMON_NET6" "-p:InteropDir=$env:INTEROP_DIR"
```

The result is `bin/Release/net10.0/LilyMod.dll`. Back up the installed DLL/config before replacing `MelonLoader/Mods/LilyMod.dll` in the modded game's external files directory while the app is stopped.

For online updates, set `CdnBaseUrl` in `UserData/LilyMod/config.json` to `https://raw.githubusercontent.com/kekwkekw/lilyange-ko/main`. Cached translations remain usable on a network failure.

From 0.7.0, offline preview requires `"UseLocalCdn": true` in the same config and a valid translation tree under `UserData/LilyMod/cdn/`. Restart the game to change this setting. A successful preview writes `local` to the status file and pauses CDN updates. Set `UseLocalCdn` to false or omit the option to resume online updates, even when old preview files remain. Debug logging alone never enables preview.

## Data and update behavior

Build from a full checkout. The build runs `src/build_seed.py` against the checked-out `manifest.json`, core dictionaries and scenario files. The DLL includes this verified offline snapshot. Rebuilding the same code with a newer CDN snapshot can change its hash. Preserve the original artifact when a particular binary hash is required.

The mod checks for updates at startup and every 20 minutes while running. It activates core data and images independently, reuses verified cache files and keeps a previous generation for recovery. A valid local `cdn/` override disables remote sync. `translation-status.json` under `UserData/LilyMod/` records the running version and sync status. `src/gacha_titles.json` only supplements the two pre-update dictionary hashes recorded in that file. Subsequent dictionaries take precedence, including removals.

The release handles `G_PlayerName` and updates the writable choice summary. Capture is off by default. Developer capture also requires a future `CaptureUntilUtc` time within eight hours of loading the configuration.

## Presentation bundles

Version 0.6.3 also reads the independently hashed gacha, news and fortune files in `manifest.files`. The client stores each approved file in its own active generation. These files arrive over the CDN on first sync. The offline snapshot supplies core text and scenarios, including the download confirmation with its dynamic file size.

Edit the data under `authoring/ko/display/` and rebuild the CDN. Match gacha overlays to a known artwork revision. The WebView translator targets in-game notice pages and requires a matching article. Keep the fortune bundle disabled until its specific in-game animation has been checked. No executable script is distributed through the presentation files.

## Earlier releases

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
