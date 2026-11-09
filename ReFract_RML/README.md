# Re:Fract // Reloaded for ResoniteModLoader (RML)

This port runs Re:Fract on classic ResoniteModLoader (`Libraries/ResoniteModLoader.dll`) instead of BepisLoader.

Re:Fract has two halves:

| Half | Runs in | Loader | Files |
|---|---|---|---|
| Engine (dynamic variables → commands) | FrooxEngine (`Renderite.Host`) | **RML** (this project) | `rml_mods/ReFract_RML.dll` |
| Renderer (Unity post-processing) | Unity renderer (`Renderer/Renderite.Renderer.exe`) | **BepInEx 5** | `Renderer/BepInEx/plugins/ReFract.Unity/ReFract_Unity.dll` (upstream 1.1.0, unchanged) |

RML can't load code into the Unity renderer, so the renderer half still needs BepInEx 5. That is a plain BepInEx 5
install in the `Renderer` folder (Doorstop `winhttp.dll`). It does **not** need BepisLoader, BepisResoniteWrapper or
RenderiteHook. RenderiteHook only copies the Doorstop files into `Renderer/` and forwards mod-manager launch
arguments, and a manual install does the same job.

The two halves talk through [InterprocessLib](https://github.com/Nytra/ResoniteInterprocessLib) v3.0.1. It has an
RML build, and it finds message types by full name, so the RML engine half works with the stock renderer plugin.

## Install (game closed)

Copy the contents of `dist/ReFract_RML/` into your Resonite folder
(`C:\Program Files (x86)\Steam\steamapps\common\Resonite\`):

```
rml_mods/ReFract_RML.dll
rml_libs/InterprocessLib.FrooxEngine.dll
rml_libs/InterprocessLib.RML_Extensions.dll
Renderer/winhttp.dll, doorstop_config.ini, .doorstop_version      (BepInEx 5.4.23.3 win_x64)
Renderer/BepInEx/core/...                                           (BepInEx 5.4.23.3)
Renderer/BepInEx/plugins/InterprocessLib.BepInEx/InterprocessLib.Unity.dll (+ BepInEx_Extensions)
Renderer/BepInEx/plugins/ReFract.Unity/ReFract_Unity.dll
```

To check it worked:
- `Renderer/BepInEx/LogOutput.log` appears and lists `Re:Fract // Reloaded (for Unity)`.
- The Resonite log shows `[ResoniteModLoader/ReFract] Re:Fract is fully loaded!`.

If `Renderer/BepInEx/LogOutput.log` never appears, Doorstop didn't find the preloader. Set an absolute path in
`Renderer/doorstop_config.ini`:
`target_assembly=C:\Program Files (x86)\Steam\steamapps\common\Resonite\Renderer\BepInEx\core\BepInEx.Preloader.dll`

To uninstall, delete the files above. Deleting `Renderer/winhttp.dll` alone turns off all renderer modding.

## Settings

The settings are the same three as upstream, shown in RML's config (for example in ResoniteModSettings):
*Debug logging*, *Always reset alpha channel* and *Ignore alpha when mirroring display*. The key names match the
renderer plugin's BepInEx keys, so changes sync both ways. The RML values are also pushed to the renderer a few
times after startup. The renderer stores its copy in `Renderer/BepInEx/config/dog.glacier.ReFractUnity.cfg`.

## Build

```
dotnet build ReFract_RML/ReFract_RML -c Release -p:ResoniteInstallOnBuild=false
```

The build uses Remora.Resonite.Sdk (see `global.json`). Only `Plugin.cs` is RML-specific. `CameraHelperFunctions.cs`,
`Extensions.cs` and `ReFractCommand.cs` are compiled straight from the upstream folders, and the Harmony patch is
copied unchanged from the upstream `Plugin.cs`.
