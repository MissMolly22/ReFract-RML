# Third-party components bundled in ReFract_RML.dll

All are included unmodified, except ReFract_Unity.dll, which is built from this repository with one change: it uses a
per-session queue name. Doorstop's `doorstop_config.ini` starts ReFract_Gate.dll (this repository) instead of BepInEx.

| Component | Version | Source | License |
|---|---|---|---|
| Re:Fract // Reloaded (ReFract_Unity.dll) | 1.1.0 | https://github.com/noblereign/ReFract-ReLoaded | MIT |
| InterprocessLib (FrooxEngine, Unity, BepInEx_Extensions) | 3.0.1 | https://github.com/Nytra/ResoniteInterprocessLib | MIT |
| BepInEx 5 core (via ResoniteModding/BepInExRenderer 5.4.233001) | 5.4.23.3 | https://github.com/BepInEx/BepInEx | LGPL-2.1 |
| HarmonyX / MonoMod / Mono.Cecil (shipped in BepInEx core) | as in BepInEx 5.4.23.3 | https://github.com/BepInEx/HarmonyX, https://github.com/MonoMod/MonoMod, https://github.com/jbevain/cecil | MIT |
| UnityDoorstop (winhttp.dll, via ResoniteModding/RenderiteHook 1.1.1) | 4.4.1 | https://github.com/NeighTools/UnityDoorstop | LGPL-2.1 |

The LGPL-2.1 components are unmodified, and their source is at the links above. They are written to disk as
separate files and can be replaced with any compatible build.
