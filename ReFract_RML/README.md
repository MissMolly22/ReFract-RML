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
| Focus on unlit and text | on | added by this port, see below |

The last four use the renderer plugin's BepInEx key names, so they sync both ways. They are also pushed to the
renderer a few times after startup.

## Added by this port

**Focus on unlit and text.** Depth of field judges distance from the camera's depth texture, and Unity leaves out
everything drawn after render queue 2500. Resonite draws every unlit material later than that (even solid ones),
and text, UI and see-through materials later still, so nametags, badges and unlit avatar parts were blurred as if
they were part of the background. For cameras with depth of field on, the renderer plugin now redraws those into
the depth texture just before post-processing:
- solid and cutout unlit, and anything else that already writes depth;
- text and UI, which cut out their own empty space, so only the letters and visible panels count;
- alpha-blended unlit pictures with a texture (badges, icons), cut out at the material's alpha cutoff. For these the
  RML half keeps one tiny local material in Userspace (never synced or saved) so that Resonite's cutout unlit
  shader stays loaded, and tells the renderer which shader it is.

Glass, particles and additive glows stay out: they have no single distance. Only deferred cameras (Resonite's
default) are affected, and nothing changes for cameras without depth of field or with the setting off. Everything
happens on the PC taking the picture, so only the photographer needs the mod.

**Cameras that are off when a world loads.** Upstream waited five frames for a camera to appear and then dropped
its settings, so a camera that was switched off (or not created yet) when its world loaded had no effects until a
setting changed. The settings are now kept and retried about once a second until the camera appears.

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
