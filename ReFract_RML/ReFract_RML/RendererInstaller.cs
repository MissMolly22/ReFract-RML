using FrooxEngine;

namespace ReFract;

/// <summary>
/// Puts the renderer half of Re:Fract (BepInEx 5 + Doorstop, InterprocessLib.Unity and ReFract_Unity) into the
/// Renderer folder when "Install renderer plugin" is on, and takes it out again when it is turned off.
/// It does the same job as RenderiteHook's Doorstop copy, so no BepisLoader is needed.
///
/// Rules:
/// - Only files this mod wrote are ever changed or deleted. They are listed in rml_config/ReFract_RML.installed.txt.
/// - If the renderer already has a BepInEx/Doorstop this mod didn't install, that loader is left alone and only the
///   plugins are added.
/// - If another copy of InterprocessLib.Unity or ReFract_Unity is already in the renderer's plugins, ours is skipped.
/// - Files the running renderer has locked are retried at the next start. Turning off always works at once, because
///   doorstop_config.ini is switched to enabled=false before anything is deleted.
/// - Doorstop starts ReFract_Gate (BepInEx/core), not BepInEx. The gate only starts BepInEx when this renderer's
///   engine was launched with ResoniteModLoader, so removing that launch option gives a vanilla renderer.
/// </summary>
internal static class RendererInstaller
{
    private const string ResourcePrefix = "payload/Renderer/";
    private const string PluginsDir = "BepInEx/plugins/";
    private const string DoorstopDll = "winhttp.dll";
    private const string DoorstopIni = "doorstop_config.ini";
    private const string OwnsLoaderLine = "#owns_loader";
    private const string OldSuffix = ".refract-old";
    private const string GateLog = "ReFract_Gate.log";

    private const string OwnRendererPlugin = "BepInEx/plugins/ReFract.Unity/ReFract_Unity.dll";

    private static readonly object _gate = new();

    /// <summary>
    /// True when the renderer plugin on disk at startup was already this DLL's own build. The renderer starts before
    /// mods load, so that is the build running in this session, and it uses the per-session queue name.
    /// </summary>
    public static bool RendererPluginIsCurrent { get; private set; }

    public static void Sync(bool enabled)
    {
        lock (_gate)
        {
            try
            {
                var rendererDir = FindRendererDir();
                if (rendererDir == null)
                {
                    ReFractMod.LogWarn("Couldn't find the Renderer folder (Renderite.Renderer.exe), so the renderer plugin wasn't changed.");
                    return;
                }

                var manifest = Manifest.Load();
                if (enabled) Install(rendererDir, manifest);
                else Uninstall(rendererDir, manifest);
                manifest.Save();
            }
            catch (Exception ex)
            {
                ReFractMod.LogErr($"Renderer plugin install/uninstall failed: {ex}");
            }
        }
    }

    private static void Install(string rendererDir, Manifest manifest)
    {
        var payload = PayloadFiles();
        DeleteMovedAside(rendererDir, manifest);
        bool foreignLoader = File.Exists(Path.Combine(rendererDir, DoorstopDll)) && !manifest.OwnsLoader;
        if (foreignLoader)
            ReFractMod.LogMsg("The renderer already has BepInEx/Doorstop that ReFract didn't install. Leaving it alone and only adding the plugins.");
        else
            manifest.OwnsLoader = true;

        int written = 0, locked = 0;
        foreach (var (rel, resource) in payload)
        {
            bool isPlugin = rel.StartsWith(PluginsDir, StringComparison.Ordinal);
            if (!isPlugin && foreignLoader) continue;

            var dest = ToPath(rendererDir, rel);
            if (isPlugin && !manifest.Files.Contains(rel) && OtherCopyExists(rendererDir, rel))
            {
                ReFractMod.LogMsg($"Skipping {rel}: another copy of {Path.GetFileName(rel)} is already in the renderer's plugins.");
                continue;
            }

            var bytes = ReadResource(resource);
            if (File.Exists(dest) && File.ReadAllBytes(dest).AsSpan().SequenceEqual(bytes))
            {
                manifest.Files.Add(rel);
                if (rel == OwnRendererPlugin) RendererPluginIsCurrent = true;
                continue;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                var tmp = dest + ".refract-tmp";
                File.WriteAllBytes(tmp, bytes);
                try
                {
                    File.Move(tmp, dest, overwrite: true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // The running renderer has this file loaded. A loaded file can't be replaced, but it can be
                    // renamed, so move it aside and put the new one in its place for the next start.
                    if (!File.Exists(dest) || !TryMoveAside(dest)) throw;
                    manifest.Files.Add(rel + OldSuffix);
                    File.Move(tmp, dest);
                }
                manifest.Files.Add(rel);
                written++;
            }
            catch (IOException)
            {
                TryDelete(dest + ".refract-tmp");
                locked++;
            }
            catch (UnauthorizedAccessException)
            {
                TryDelete(dest + ".refract-tmp");
                locked++;
            }
        }

        if (written > 0)
            ReFractMod.LogMsg($"Installed {written} renderer file(s) into {rendererDir}. Restart Resonite to load the renderer half of Re:Fract.");
        if (locked > 0)
            ReFractMod.LogWarn($"{locked} renderer file(s) are in use by the running renderer; they'll be updated at the next start.");
    }

    private static void Uninstall(string rendererDir, Manifest manifest)
    {
        if (manifest.Files.Count == 0) return;

        // Switch Doorstop off first. This file is only read when the renderer starts, so it's never locked.
        if (manifest.OwnsLoader && manifest.Files.Contains(DoorstopIni))
        {
            var ini = Path.Combine(rendererDir, DoorstopIni);
            if (File.Exists(ini))
            {
                var lines = File.ReadAllLines(ini).Select(l =>
                    l.TrimStart().StartsWith("enabled", StringComparison.OrdinalIgnoreCase) && l.Contains('=') ? "enabled=false" : l);
                File.WriteAllLines(ini, lines);
            }
        }

        // Plugins and BepInEx core first, Doorstop last.
        var order = manifest.Files
            .OrderBy(f => f == DoorstopIni ? 3 : f == DoorstopDll ? 2 : f.StartsWith(PluginsDir) ? 0 : 1)
            .ToList();
        int removed = 0;
        foreach (var rel in order)
        {
            // Keep the (now disabled) ini while winhttp.dll is still there, so Doorstop stays off.
            if (rel == DoorstopIni && File.Exists(Path.Combine(rendererDir, DoorstopDll))) continue;
            var path = ToPath(rendererDir, rel);
            if (!File.Exists(path) || TryDelete(path))
            {
                manifest.Files.Remove(rel);
                removed++;
            }
            else if (!rel.EndsWith(OldSuffix, StringComparison.Ordinal) && TryMoveAside(path))
            {
                // A loaded DLL (winhttp.dll is always loaded, since the renderer starts before mods) can't be deleted,
                // but Windows lets it be renamed. Doorstop is then gone at the next start, and the renamed file is
                // deleted on a later start.
                manifest.Files.Remove(rel);
                manifest.Files.Add(rel + OldSuffix);
                removed++;
            }
        }

        // The gate's one-line-per-decision log belongs to our loader too.
        if (manifest.OwnsLoader) TryDelete(ToPath(rendererDir, GateLog));

        // Only empty folders go; BepInEx's own config/logs (if it ran) stay.
        foreach (var dir in new[] { "BepInEx/plugins/ReFract.Unity", "BepInEx/plugins/InterprocessLib.BepInEx", "BepInEx/core", "BepInEx/plugins", "BepInEx" })
            TryDeleteEmptyDir(ToPath(rendererDir, dir));

        if (manifest.Files.Count == 0)
        {
            manifest.OwnsLoader = false;
            ReFractMod.LogMsg($"Removed the renderer half of Re:Fract ({removed} file(s)).");
        }
        else
        {
            ReFractMod.LogMsg($"Turned the renderer half of Re:Fract off. {manifest.Files.Count} file(s) are in use and will be removed at the next start.");
        }
    }

    private static string? FindRendererDir()
    {
        try
        {
            var path = Engine.Current?.RenderSystem?.RendererPath;
            if (!string.IsNullOrEmpty(path))
            {
                var dir = Path.GetDirectoryName(path);
                if (dir != null && Directory.Exists(dir)) return dir;
            }
        }
        catch { /* fall back below */ }

        var gameDir = Path.GetDirectoryName(typeof(Engine).Assembly.Location) ?? AppContext.BaseDirectory;
        var fallback = Path.Combine(gameDir, "Renderer");
        return File.Exists(Path.Combine(fallback, "Renderite.Renderer.exe")) ? fallback : null;
    }

    private static bool OtherCopyExists(string rendererDir, string rel)
    {
        var plugins = ToPath(rendererDir, PluginsDir);
        if (!Directory.Exists(plugins)) return false;
        var ours = Path.GetFullPath(ToPath(rendererDir, rel));
        return Directory.EnumerateFiles(plugins, Path.GetFileName(rel), SearchOption.AllDirectories)
            .Any(f => !string.Equals(Path.GetFullPath(f), ours, StringComparison.OrdinalIgnoreCase));
    }

    private static List<(string Rel, string Resource)> PayloadFiles() =>
        typeof(RendererInstaller).Assembly.GetManifestResourceNames()
            .Select(n => (Norm: n.Replace('\\', '/'), Res: n))
            .Where(x => x.Norm.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            .Select(x => (x.Norm.Substring(ResourcePrefix.Length), x.Res))
            .ToList();

    private static byte[] ReadResource(string name)
    {
        using var s = typeof(RendererInstaller).Assembly.GetManifestResourceStream(name)!;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    private static string ToPath(string root, string rel) =>
        Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));

    private static bool TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); return true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>Deletes files moved aside on an earlier start; they are no longer loaded by anything.</summary>
    private static void DeleteMovedAside(string rendererDir, Manifest manifest)
    {
        foreach (var rel in manifest.Files.Where(f => f.EndsWith(OldSuffix, StringComparison.Ordinal)).ToList())
            if (TryDelete(ToPath(rendererDir, rel)))
                manifest.Files.Remove(rel);
    }

    private static bool TryMoveAside(string path)
    {
        try
        {
            var aside = path + OldSuffix;
            if (File.Exists(aside)) File.Delete(aside);
            File.Move(path, aside);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static void TryDeleteEmptyDir(string dir)
    {
        try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); }
        catch { /* not important */ }
    }

    /// <summary>Which renderer files this mod wrote (paths relative to the Renderer folder).</summary>
    private sealed class Manifest
    {
        public bool OwnsLoader;
        public readonly HashSet<string> Files = new(StringComparer.Ordinal);

        private static string FilePath
        {
            get
            {
                var gameDir = Path.GetDirectoryName(typeof(Engine).Assembly.Location) ?? AppContext.BaseDirectory;
                return Path.Combine(gameDir, "rml_config", "ReFract_RML.installed.txt");
            }
        }

        public static Manifest Load()
        {
            var m = new Manifest();
            if (!File.Exists(FilePath)) return m;
            foreach (var raw in File.ReadAllLines(FilePath))
            {
                var line = raw.Trim();
                if (line == OwnsLoaderLine) m.OwnsLoader = true;
                else if (line.Length > 0 && !line.StartsWith('#')) m.Files.Add(line);
            }
            return m;
        }

        public void Save()
        {
            if (Files.Count == 0 && !OwnsLoader)
            {
                if (File.Exists(FilePath)) File.Delete(FilePath);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var lines = new List<string> { "# Renderer files written by the ReFract RML mod (relative to the Renderer folder). Don't edit." };
            if (OwnsLoader) lines.Add(OwnsLoaderLine);
            lines.AddRange(Files.OrderBy(f => f, StringComparer.Ordinal));
            File.WriteAllLines(FilePath, lines);
        }
    }
}
