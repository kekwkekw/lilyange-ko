# LilyMod Android 0.5.2

Requires .NET 10 SDK, LemonLoader v0.7.4 Android loader assemblies, and the game's generated IL2CPP interop assemblies. Game/loader binaries are not included.

```powershell
dotnet build LilyMod.Android.csproj -c Release -p:LemonNet6=<loader-net6-directory> -p:InteropDir=<generated-interop-directory>
```

The result is `bin/Release/net10.0/LilyMod.dll`. Back up the installed DLL/config before replacing `MelonLoader/Mods/LilyMod.dll` in the modded game's external files directory while the app is stopped.

For online updates, `UserData/LilyMod/config.json` should use `CdnBaseUrl=https://raw.githubusercontent.com/kekwkekw/lilyange-ko/main`. An existing `UserData/LilyMod/cdn/` directory is an intentional local override; archive it outside that path when restoring normal CDN operation. Cached translations remain usable on a network failure.

0.5.2 removes the unused ui_scoped download and excludes conflicting translations from cross-endpoint fallback. The existing endpoint/path mappings and scenario source guards remain in effect.
