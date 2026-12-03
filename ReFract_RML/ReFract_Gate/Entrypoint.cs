using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace Doorstop;

/// <summary>
/// Doorstop calls Doorstop.Entrypoint.Start() in its target assembly as soon as the renderer's Mono runtime starts.
/// This gate decides whether to start BepInEx at all:
///   1. Find this renderer's engine: the Renderite.Host process whose "-shmprefix P" matches our "-QueueName P_...".
///   2. Start BepInEx only if that engine's command line loads ResoniteModLoader and rml_mods has ReFract_RML.dll.
/// If the engine can't be identified (for example under Proton, where the engine may run outside Wine), it falls back
/// to starting BepInEx, which is how things worked before the gate existed. Every decision is written to
/// Renderer/ReFract_Gate.log.
/// </summary>
public static class Entrypoint
{
    private static readonly StringBuilder _log = new();

    public static void Start()
    {
        string rendererDir = AppDomain.CurrentDomain.BaseDirectory;
        try
        {
            var processPath = Environment.GetEnvironmentVariable("DOORSTOP_PROCESS_PATH");
            if (!string.IsNullOrEmpty(processPath)) rendererDir = Path.GetDirectoryName(processPath)!;

            if (ShouldLoad(rendererDir))
                StartBepInEx(rendererDir);
        }
        catch (Exception ex)
        {
            Log("Gate failed: " + ex);
        }
        finally
        {
            try { File.WriteAllText(Path.Combine(rendererDir, "ReFract_Gate.log"), _log.ToString()); } catch { }
        }
    }

    private static bool ShouldLoad(string rendererDir)
    {
        var gameDir = Path.GetDirectoryName(rendererDir.TrimEnd('\\', '/'))!;
        Log($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} Renderer: {rendererDir}");

        if (!File.Exists(Path.Combine(Path.Combine(gameDir, "rml_mods"), "ReFract_RML.dll")))
        {
            Log("rml_mods has no ReFract_RML.dll: not loading mods (vanilla renderer).");
            return false;
        }

        var queueName = ArgValue(Environment.GetCommandLineArgs(), "QueueName");
        if (queueName == null)
        {
            Log("No -QueueName argument: loading mods (can't identify the engine).");
            return true;
        }

        Process[] hosts;
        try { hosts = Process.GetProcessesByName("Renderite.Host"); }
        catch (Exception ex) { Log("Couldn't list processes: " + ex.Message + ". Loading mods."); return true; }

        foreach (var host in hosts)
        {
            string? cmd = CommandLine(host);
            if (cmd == null) { Log($"Renderite.Host {host.Id}: command line unreadable."); continue; }

            var prefix = ArgValue(SplitArgs(cmd), "shmprefix");
            if (prefix == null || !queueName.StartsWith(prefix + "_", StringComparison.Ordinal))
            {
                Log($"Renderite.Host {host.Id}: not this renderer's engine.");
                continue;
            }

            bool rml = cmd.IndexOf("ResoniteModLoader", StringComparison.OrdinalIgnoreCase) >= 0;
            Log($"Renderite.Host {host.Id} is this renderer's engine; ResoniteModLoader in its launch options: {rml}.");
            Log(rml ? "Loading mods." : "Not loading mods (vanilla renderer).");
            return rml;
        }

        Log("This renderer's engine wasn't found: loading mods.");
        return true;
    }

    private static void StartBepInEx(string rendererDir)
    {
        var preloader = Path.Combine(rendererDir, Path.Combine("BepInEx", Path.Combine("core", "BepInEx.Preloader.dll")));
        if (!File.Exists(preloader))
        {
            Log("BepInEx.Preloader.dll is missing: nothing to load.");
            return;
        }

        // BepInEx finds its own folders from the path Doorstop says it invoked, so point that at the preloader.
        Environment.SetEnvironmentVariable("DOORSTOP_INVOKE_DLL_PATH", preloader);
        var entry = Assembly.LoadFile(preloader).GetType("Doorstop.Entrypoint", throwOnError: true)!
            .GetMethod("Start", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
        Log("Starting BepInEx.");
        entry.Invoke(null, null);
    }

    private static string? ArgValue(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i].TrimStart('-', '/').Equals(name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1].Trim('"');
        return null;
    }

    private static string[] SplitArgs(string cmd)
    {
        var parts = new System.Collections.Generic.List<string>();
        var cur = new StringBuilder();
        bool quoted = false;
        foreach (char c in cmd)
        {
            if (c == '"') { quoted = !quoted; continue; }
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (cur.Length > 0) { parts.Add(cur.ToString()); cur.Clear(); }
                continue;
            }
            cur.Append(c);
        }
        if (cur.Length > 0) parts.Add(cur.ToString());
        return parts.ToArray();
    }

    private static void Log(string line) => _log.AppendLine(line);

    // ---- Reading another process's command line (Windows 8.1+: ProcessCommandLineInformation) ----

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const int ProcessCommandLineInformation = 60;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int infoClass, IntPtr info, int length, out int returnLength);

    private static string? CommandLine(Process p)
    {
        IntPtr handle = IntPtr.Zero, buffer = IntPtr.Zero;
        try
        {
            handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
            if (handle == IntPtr.Zero) return null;

            int size = 8192;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                buffer = Marshal.AllocHGlobal(size);
                int status = NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, size, out int needed);
                if (status == 0)
                {
                    // The buffer starts with a UNICODE_STRING whose Buffer points into the same block.
                    int length = (ushort)Marshal.ReadInt16(buffer);
                    IntPtr text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
                    return length == 0 || text == IntPtr.Zero ? "" : Marshal.PtrToStringUni(text, length / 2);
                }
                Marshal.FreeHGlobal(buffer);
                buffer = IntPtr.Zero;
                if (needed <= size) return null;
                size = needed;
            }
            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            if (handle != IntPtr.Zero) CloseHandle(handle);
        }
    }
}
