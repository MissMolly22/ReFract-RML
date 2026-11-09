using System.Reflection;

namespace ReFract;

/// <summary>
/// Loads InterprocessLib.FrooxEngine from inside this DLL when it isn't already in rml_libs, so the mod is a single
/// file. If another mod already put InterprocessLib in rml_libs, normal resolution finds that copy first and this
/// handler never runs.
/// </summary>
internal static class EmbeddedLibs
{
    private const string Prefix = "lib/";
    private static bool _registered;
    private static readonly Dictionary<string, Assembly> _loaded = new(StringComparer.OrdinalIgnoreCase);

    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
    }

    private static Assembly? Resolve(object? sender, ResolveEventArgs args)
    {
        var name = new AssemblyName(args.Name).Name;
        if (name == null) return null;

        lock (_loaded)
        {
            if (_loaded.TryGetValue(name, out var done)) return done;

            // Already loaded under another context (e.g. a different mod's copy)? Reuse it.
            var existing = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == name);
            if (existing != null) return _loaded[name] = existing;

            using var stream = typeof(EmbeddedLibs).Assembly.GetManifestResourceStream(Prefix + name + ".dll");
            if (stream == null) return null;
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            var asm = Assembly.Load(ms.ToArray());
            ReFractMod.LogMsg($"Loaded embedded {name} {asm.GetName().Version}");
            return _loaded[name] = asm;
        }
    }
}
