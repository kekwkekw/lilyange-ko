# LilyMod Android 0.5.16

Requires .NET 10 SDK, LemonLoader v0.7.4 Android loader assemblies, and the game's generated IL2CPP interop assemblies. Game/loader binaries are not included.

```powershell
dotnet build LilyMod.Android.csproj -c Release -p:LemonNet6=<loader-net6-directory> -p:InteropDir=<generated-interop-directory>
```

The result is `bin/Release/net10.0/LilyMod.dll`. Back up the installed DLL/config before replacing `MelonLoader/Mods/LilyMod.dll` in the modded game's external files directory while the app is stopped.

For online updates, `UserData/LilyMod/config.json` should use `CdnBaseUrl=https://raw.githubusercontent.com/kekwkekw/lilyange-ko/main`. An existing `UserData/LilyMod/cdn/` directory is an intentional local override; archive it outside that path when restoring normal CDN operation. Cached translations remain usable on a network failure.

0.5.11 separates newly published CDN files from stale shared-cache responses by adding a run nonce to the manifest request and the expected SHA-256 to catalog and payload requests. 0.5.13 also covers the game's `LoadTexture(GameObject, url, Action, dummyPath)` image path and falls back from revision-suffixed image URLs (for example `?2606161000`) to the canonical URL catalog key. Exact revision-specific entries still take precedence. Existing endpoint/path mappings, response hash checks, and scenario source guards remain in effect.

UI templates may opt in to translating captured labels with `translate_captures: [0]`, where zero refers to `{0}` / regex group 1. The unlock templates use this for known story and quest titles. The runtime resolves exact registered labels and unambiguous numeric title rules without recursively applying label templates. Unknown, withheld, or conflicting titles retain the original whole message. Older clients ignore this optional field, so the captured-title fix requires the rebuilt `LilyMod.dll` as well as the regenerated CDN templates.

Run the isolated runtime regression checks with the .NET 9 SDK or later:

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

0.5.16 retries an incomplete CDN startup sync up to three times at 30-second intervals. Core/image hash mismatches and image download failures prevent completion; shutdown cancels pending work. Previously verified cache remains available during network recovery.
