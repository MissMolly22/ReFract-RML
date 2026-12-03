# Re:Fract // Reloaded for ResoniteModLoader (RML)

This is a one-DLL RML build of Re:Fract. You drop `ReFract_RML.dll` into `rml_mods` and turn on one setting. You
don't need BepisLoader, Gale/Thunderstore or anything in `rml_libs`.

## Why the mod installs something into the renderer

Re:Fract's effects (depth of field, bloom, colour grading…) are Unity post-processing. Since the renderer split,
Unity runs in its own program, `Renderer/Renderite.Renderer.exe`, and RML only loads into the engine. So Re:Fract
still needs a small plugin inside the renderer. The renderer's only mod loader is BepInEx 5 started by Doorstop
(`winhttp.dll`). The old NeosModLoader Re:Fract (BlueCyro) edited Unity objects directly, which only worked while
Unity ran inside the same program as the engine. It can't be revived.

This DLL carries everything and installs it for you, which is the same job RenderiteHook does for BepisLoader users.

| Inside `ReFract_RML.dll` | Goes to |
|---|---|
| Engine half (dynamic variables → renderer commands) | runs from `rml_mods` |
| InterprocessLib.FrooxEngine 3.0.1 | loaded from inside the DLL. If `rml_libs` already has a copy, that copy is used |
| Doorstop 4.4.1 (`winhttp.dll`, `doorstop_config.ini`, `.doorstop_version`), from RenderiteHook 1.1.1 | `Renderer/` |
| BepInEx 5.4.23.3 core, from BepInExRenderer 5.4.233001 | `Renderer/BepInEx/core/` |
| ReFract_Gate (built from `ReFract_Gate/`), which Doorstop starts instead of BepInEx | `Renderer/BepInEx/core/` |
| InterprocessLib.Unity + BepInEx_Extensions 3.0.1 | `Renderer/BepInEx/plugins/InterprocessLib.BepInEx/` |
| ReFract_Unity 1.1.0 (upstream, rebuilt to use a per-session queue name) | `Renderer/BepInEx/plugins/ReFract.Unity/` |

## Use

1. Put `ReFract_RML.dll` in `rml_mods`.
2. Start Resonite. In the mod's settings (for example ResoniteModSettings), turn on **Install renderer plugin**.
3. Restart Resonite. The renderer half loads from then on.

**Linux / Steam Deck (Proton):** Doorstop only loads if Wine uses its `winhttp.dll`. Add this to Resonite's Steam
launch options: `WINEDLLOVERRIDES="winhttp=n,b" %command%`. Windows needs nothing extra.

To check it worked:
- `Renderer/ReFract_Gate.log` says *Loading mods.*
- `Renderer/BepInEx/LogOutput.log` appears and lists *Re:Fract // Reloaded (for Unity)*.
- The Resonite log shows `[ResoniteModLoader/ReFract] Re:Fract is fully loaded!`.

**Playing vanilla:** remove `-LoadAssembly Libraries/ResoniteModLoader.dll` from the launch options and the renderer
runs without BepInEx too. Doorstop starts the small `ReFract_Gate.dll`, which finds this renderer's engine and starts
BepInEx only if that engine was launched with ResoniteModLoader and `rml_mods` has `ReFract_RML.dll`. Each decision is
written to `Renderer/ReFract_Gate.log`. If the gate can't find the engine (possible under Proton), it loads BepInEx
as before.

How the installer behaves:
- **Ownership:** it only ever changes or deletes files it wrote itself. They are listed in
  `rml_config/ReFract_RML.installed.txt`.
- **Existing BepInEx:** if the renderer already has a BepInEx/Doorstop it didn't install, that loader is left
  alone and only the plugins are added.
- **Existing ReFract or InterprocessLib:** if another copy of `ReFract_Unity.dll` or `InterprocessLib.Unity.dll` is
  already in the renderer's plugins (a Gale install, say), that file is skipped.
- **Turning it off** switches `doorstop_config.ini` to `enabled=false` straight away, then deletes the files. Files
  the running renderer has locked are removed at the next start. BepInEx's own `config/` and log stay if it ever ran.
- **Updates:** files are only rewritten when they differ, so a new version of this DLL updates the renderer files
  at the next start.

## Settings

| Setting | Default | |
|---|---|---|
| Install renderer plugin | off | described above |
| Debug logging | off | same as upstream |
| Always reset alpha channel | off | same as upstream |
| Ignore alpha when mirroring display | off | same as upstream |

The last three use the renderer plugin's BepInEx key names, so they sync both ways. They are also pushed to the
renderer a few times after startup.

## Build

```
dotnet build ReFract_RML/ReFract_RML -c Release -p:ResoniteInstallOnBuild=false
```

The build uses Remora.Resonite.Sdk (`global.json`). The bundled binaries are in `lib/` and `payload/`; see
`THIRD_PARTY_NOTICES.md`. Only `Plugin.cs`, `EmbeddedLibs.cs`, `RendererInstaller.cs` and `ReFract_Gate/` are
RML-specific. The renderer plugin in `payload/` is built from `ReFract_Unity/` (changed only to use a per-session
queue name).
`CameraHelperFunctions.cs`, `Extensions.cs` and `ReFractCommand.cs` are compiled straight from the upstream folders,
and the Harmony patch is copied unchanged from the upstream `Plugin.cs`.
