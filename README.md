# Re:Fract // Reloaded for ResoniteModLoader

An unofficial [ResoniteModLoader](https://github.com/resonite-modding-group/ResoniteModLoader) (RML) port of
**[Re:Fract // Reloaded](https://github.com/noblereign/ReFract-ReLoaded)** by Noble. Re:Fract lets Resonite cameras use
Unity post-processing effects, such as depth of field, bloom and colour grading. For what the mod does and how to
build cameras for it, see the [original mod](https://github.com/noblereign/ReFract-ReLoaded).

> [!NOTE]
> **This RML port was vibe coded with Claude Code (Opus 5.5).** It has been tested in-game, but if something
> breaks, please open an issue here rather than on the original mod.

## You only need RML

This port is a single DLL. You don't need BepisLoader, Gale/Thunderstore, InterprocessLib, or anything in
`rml_libs`. Everything else it needs is inside `ReFract_RML.dll`.

## Install

1. Download `ReFract_RML.dll` from [Releases](https://github.com/MissMolly22/ReFract-RML/releases) and put it in
   `Resonite/rml_mods`.
2. Start Resonite. In ReFract's mod settings, turn on **Install renderer plugin**.
3. Restart Resonite.

**Linux / Steam Deck (Proton):** also add `WINEDLLOVERRIDES="winhttp=n,b" %command%` to Resonite's Steam launch
options.

## Playing without mods

Remove `-LoadAssembly Libraries/ResoniteModLoader.dll` from your launch options. The renderer then runs fully
vanilla as well.

To remove the port completely, turn **Install renderer plugin** off, restart Resonite, then delete the DLL.

## Added by this port

- **Focus on unlit and text** (setting, on by default): depth of field now focuses unlit materials, nametags, badges
  and text at their real distance, instead of blurring them like the background behind them.
- Cameras that are switched off when a world loads get their effects once they're switched on, instead of losing
  them until a setting changes.

Details are in [ReFract_RML/README.md](ReFract_RML/README.md#added-by-this-port).

## Known issue

Spawning "DeliciousCam Re:Fract by orange" closes the renderer, even on a vanilla install. It's a Resonite bug,
not caused by this mod.

## More detail

How the installer works, the settings and build steps are in [ReFract_RML/README.md](ReFract_RML/README.md).
Bundled components and their licences are in [THIRD_PARTY_NOTICES.md](ReFract_RML/THIRD_PARTY_NOTICES.md).

## Credits

All credit for Re:Fract goes to [Noble](https://github.com/noblereign/ReFract-ReLoaded) and the people credited
there. This repository keeps the original mod's history and its [MIT licence](LICENSE).
