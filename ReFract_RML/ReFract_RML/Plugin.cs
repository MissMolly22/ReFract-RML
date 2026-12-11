using System.Reflection;
using System.Runtime.CompilerServices;
using FrooxEngine;
using HarmonyLib;
using InterprocessLib;
using ResoniteModLoader;

// ResoniteModLoader entry point for Re:Fract // Reloaded.
// Everything below the "Upstream patch" marker is copied unchanged from ReFract_FrooxEngine/Plugin.cs;
// this file only swaps the BepisLoader plumbing (BasePlugin, BepInEx config, ManualLogSource) for RML's.
// One DLL: InterprocessLib is embedded (EmbeddedLibs) and the renderer half is installed by RendererInstaller.

namespace ReFract;

public class ReFractMod : ResoniteMod
{
    public override string Name => "ReFract";
    public override string Author => "Noble, yosh, pocoworks, Cyro (RML port: Miss-Molly)";
    public override string Version => "1.1.0";
    public override string Link => "https://github.com/MissMolly22/ReFract-RML";

    [AutoRegisterConfigKey]
    internal static readonly ModConfigurationKey<bool> InstallRenderer = new("Install renderer plugin",
        "Turns ReFract's camera effects on. Restart Resonite after changing this. Off removes everything ReFract added.",
        () => false);

    // Key names must match the renderer plugin's BepInEx config keys exactly: they are synced by name.
    [AutoRegisterConfigKey]
    internal static readonly ModConfigurationKey<bool> DebugLogging = new("Debug logging",
        "Detailed logs for troubleshooting. Logs grow fast, so leave it off normally.",
        () => false);

    [AutoRegisterConfigKey]
    internal static readonly ModConfigurationKey<bool> ForceRemoveAlpha = new("Always reset alpha channel",
        "Makes every photo fully opaque. ReFract normally stores depth in a photo's transparency.",
        () => false);

    [AutoRegisterConfigKey]
    internal static readonly ModConfigurationKey<bool> IgnoreTransparencyOnBlit = new("Ignore alpha when mirroring display",
        "Streaming Camera's Mirror to Display ignores transparency.",
        () => false);

    [AutoRegisterConfigKey]
    internal static readonly ModConfigurationKey<bool> FocusUnlitAndText = new("Focus on unlit and text",
        "Depth of field focuses unlit parts, nametags and text by their real distance.",
        () => true);

    internal static ModConfiguration? Config;

    public override void OnEngineInit()
    {
        // Must come before anything touches InterprocessLib types.
        EmbeddedLibs.Register();
        Config = GetConfiguration();

        RendererInstaller.Sync(Config?.GetValue(InstallRenderer) == true);
        InstallRenderer.OnChanged += value => RendererInstaller.Sync(value is true);

        if (!Interprocess.Start()) return;

        try
        {
            new Harmony("dog.glacier.ReFract").PatchAll(typeof(ReFractMod).Assembly);
            Msg("Re:Fract is fully loaded!");
        }
        catch (Exception ex)
        {
            Error($"Re:Fract failed to patch: {ex}");
        }
    }

    internal static void LogMsg(string s) => Msg(s);
    internal static void LogWarn(string s) => Warn(s);
    internal static void LogErr(string s) => Error(s);
}

/// <summary>Everything that touches InterprocessLib types lives here, so it only loads after EmbeddedLibs is ready.</summary>
internal static class Interprocess
{
    private static readonly ModConfigurationKey<bool>[] SyncedKeys =
        { ReFractMod.DebugLogging, ReFractMod.ForceRemoveAlpha, ReFractMod.IgnoreTransparencyOnBlit, ReFractMod.FocusUnlitAndText };

    private static readonly HashSet<ModConfigurationKey> _receiving = new();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Start()
    {
        try
        {
            // Same owner id and authority as the BepisLoader build. The queue name is per session when the renderer
            // plugin running now is this DLL's own build; otherwise it is the stock fixed name.
            var queueName = QueueName();
            ReFractMod.LogMsg($"Re:Fract is using queue {queueName}");
            var m = new Messenger("dog.glacier.ReFract", true, queueName);
            Plugin._messenger = m;
            foreach (var key in SyncedKeys) SyncBool(m, key);
            FocusHelper.Start();

            Engine.Current.OnShutdownRequest += _ => Plugin._messenger?.Dispose();
        }
        catch (Exception ex)
        {
            ReFractMod.LogErr($"Re:Fract could not set up interprocess: {ex}");
            return false;
        }

        // Changes are only sent when they happen, so push our values a few times early on: the renderer may
        // start before or after us. It saves them into its own BepInEx config too.
        _ = Task.Run(async () =>
        {
            foreach (var delay in new[] { 5, 15, 45 })
            {
                await Task.Delay(TimeSpan.FromSeconds(delay));
                foreach (var key in SyncedKeys) Send(key);
            }
        });
        return true;
    }

    /// <summary>
    /// The stock plugins share one fixed queue name across every launch, so a process left over from an earlier
    /// launch can feed stale messages into a new session. Our renderer build appends the game's own per-session
    /// renderer queue name (passed to the renderer as -QueueName), which the engine keeps in RenderSystem.
    /// </summary>
    private static string QueueName()
    {
        const string baseName = "dog.glacier.ReFract";
        if (!RendererInstaller.RendererPluginIsCurrent) return baseName;
        try
        {
            var rs = Engine.Current?.RenderSystem;
            var host = rs == null ? null : AccessTools.Field(typeof(RenderSystem), "_messagingHost")?.GetValue(rs);
            if (host?.GetType().GetProperty("QueueName")?.GetValue(host) is string name && name.Length > 0)
                return baseName + "-" + name;
            ReFractMod.LogWarn("Couldn't read the renderer's queue name; Re:Fract may not reach the renderer this session.");
        }
        catch (Exception ex)
        {
            ReFractMod.LogWarn($"Couldn't read the renderer's queue name: {ex.Message}");
        }
        return baseName;
    }

    // Same behaviour as InterprocessLib's RML_Extensions.SyncConfigEntry, without needing that extra DLL.
    private static void SyncBool(Messenger m, ModConfigurationKey<bool> key)
    {
        m.ReceiveValue<bool>(key.Name, value =>
        {
            lock (_receiving) _receiving.Add(key);
            try { ReFractMod.Config?.Set(key, value); }
            finally { lock (_receiving) _receiving.Remove(key); }
        });
        key.OnChanged += _ =>
        {
            lock (_receiving) if (_receiving.Contains(key)) return;
            Send(key);
        };
    }

    private static void Send(ModConfigurationKey<bool> key)
    {
        try
        {
            if (Plugin._messenger != null && ReFractMod.Config != null)
                Plugin._messenger.SendValue(key.Name, ReFractMod.Config.GetValue(key));
        }
        catch (Exception ex)
        {
            ReFractMod.LogWarn($"Re:Fract could not send '{key.Name}' to the renderer: {ex.Message}");
        }
    }
}

/// <summary>Stands in for BepInEx's ManualLogSource so the upstream code compiles unchanged.</summary>
internal sealed class RmlLog
{
    public void LogInfo(string s) => ReFractMod.LogMsg(s);
    public void LogMessage(string s) => ReFractMod.LogMsg(s);
    public void LogWarning(string s) => ReFractMod.LogWarn(s);
    public void LogError(string s) => ReFractMod.LogErr(s);
    // Upstream logs per-change detail at debug level; keep it behind the "Debug logging" setting so logs stay small.
    public void LogDebug(string s)
    {
        if (ReFractMod.Config?.GetValue(ReFractMod.DebugLogging) == true) ReFractMod.LogMsg(s);
    }
}

public static class Plugin
{
    internal static readonly RmlLog Log = new();
    public static Messenger? _messenger;

    public static string DynVarKeyString => "Re.Fract_";
    public static string DynVarCamKeyString => "Re.Fract_Camera_";
    public static string ReFractTag => "Re:FractCameraSpace";

    private static void DoDebugLog(string input) => Log.LogDebug(input);

    // ---- Upstream patch (copied unchanged from ReFract_FrooxEngine/Plugin.cs) ----
    [HarmonyPatch]
    public class DynamicVariableBase_Patch
    {
        // Patching ComponentBase because harmony A) Sucks at patching generic methods, and B) The entry component I had to target doesn't override OnStart
        // Actually patching Component because ComponentBase wasnt working well for some reason???? like it'd catch a couple at the start but then never again 😭 - Noble
        [HarmonyPatch(typeof(Component), "Initialize")]
        [HarmonyPostfix]
        public static void ParentReferencePostfix(Component __instance)
        {
            // Check if the component is a dynamic value variable
            Type t = __instance.GetType();
            if (t.IsConstructedGenericType && t.GetGenericTypeDefinition() == typeof(DynamicValueVariable<>))
            {
                // Get the field reference for the "Value" field on the variable
                FieldInfo? field = t.GetField("Value", BindingFlags.Instance | BindingFlags.Public);
                if (field == null)
                    return;

                // Get the IField for it
                IField Value = (IField)field.GetValue(__instance);

                // Get the handler field for the dynamic variable (the meat of dynvars)
                var handlerField = t.BaseType.GetField("handler", BindingFlags.Instance | BindingFlags.NonPublic);

                // i'm sorry but i'm doing this with reflection twin
                var genericType = t.GetGenericArguments()[0];
                var dynvarCamSetter = typeof(DynamicVariableBase_Patch).GetMethod("DynvarCamSetter").MakeGenericMethod(genericType);

                // Subscribe to the Changed event on the value field.
                // I sorely wish I could have just patched the function in the variable space that handles all changes variables send ;_;
                Value.Changed += (IChangeable c) => {
                    var handler = handlerField.GetValue(__instance);
                    dynvarCamSetter.Invoke(null, new object[] { __instance, handler });
                };
                //DoDebugLog($"Re:Fract: Found DynamicValueVariable {__instance.Name} ({__instance.WorkerType} @ {__instance.ReferenceID})");
            }
            // Specifically also check if it's a camera variable
            else if (t == typeof(DynamicReferenceVariable<Camera>))
            {
                DoDebugLog($"Re:Fract: Found Camera Variable {__instance.Name} ({__instance.WorkerType} @ {__instance.ReferenceID})");
                // Get the Reference fieldinfo
                FieldInfo? field = t.GetField("Reference", BindingFlags.Instance | BindingFlags.Public);
                if (field == null) return;
                
                // Get the actual syncref
                ISyncRef Reference = (ISyncRef)field.GetValue(__instance);
                DynamicReferenceVariable<Camera>? camVar = __instance as DynamicReferenceVariable<Camera>;
                // Store the name of the variable for later
                string? CamName = camVar?.VariableName.Value;

                DoDebugLog($"Re:Fract: {__instance.Name} ({__instance.ReferenceID}) camera name: {CamName} ");

                // I *should* be okay not unsubbing these events since the object they're attached to gets destroyed (and thus the object listening to these events)
                Reference.Changed += (IChangeable c) => {
                    string? Name = camVar?.VariableName.Value;
                    SyncRef<Camera>? refVar = c as SyncRef<Camera>;

                    // Handler delegate that can unsubscribe itself
                    // This'll be used for when a camera is dropped into the dynvar.
                    // Will be used to subscribe to changed events on the camera's "PostProcessing" checkbox and the camera's slot's "Active" checkbox, and refreshes the camera whenever they become active.
                    Action<IChangeable>? handler = null;
                    handler = delegate(IChangeable c2)
                    {
                        if (c2 is Sync<bool> active && refVar != null && refVar.Target != null && camVar != null)
                        {
                            DoDebugLog($"Re:Fract : Camera \"{Name}\" is {(active ? "active" : "inactive")}!");
                            if (active)
                            {
                                Engine.Current.WorldManager.FocusedWorld.RunInUpdates(2, () => CameraHelperFunctions.RefreshCameraState(camVar, refVar.Target as Camera));
                            }
                        }
                        else if (c2 is Sync<bool> active2)
                        {
                            DoDebugLog($"Re:Fract : Camera \"{Name}\" is no longer valid, unsubscribing!");
                            active2.Changed -= handler;
                        }
                    };
                    // If the camera is dropped into the dynvar, refresh it, then subscribe to the aforementioned changed events.
                    if (camVar != null && Name != null && Name.StartsWith(DynVarCamKeyString) && refVar != null && refVar.Target != null)
                    {
                        CameraHelperFunctions.RefreshCameraState(camVar, refVar.Target as Camera);
                        DoDebugLog($"Re:Fract : Camera \"{Name}\" updated!");

                        // Just to be extra safe ;) (Though I am under no illusions that juggling events is uh... not great)
                        Sync<bool> cameraSlotActive = refVar.Target.Slot.ActiveSelf_Field;
                        Sync<bool> cameraPostProcessActive = refVar.Target.Postprocessing;

                        var ev = typeof(SyncElement).GetEvent("Changed", BindingFlags.Public | BindingFlags.Instance);
                        var fi = typeof(SyncElement).GetField(ev.Name, AccessTools.all);

                        // Make sure we aren't already subscribed so we don't add duplicate subscriptions.
                        Delegate? del = fi.GetValue(refVar.Target.Slot.ActiveSelf_Field) as Delegate;
                        if (del == null || !del.HasSubscriber(handler))
                        {
                            refVar.Target.Slot.ActiveSelf_Field.Changed += handler;
                            DoDebugLog($"Re:Fract : Camera \"{Name}\" subscribed to slot active state!");
                        }

                        del = fi.GetValue(refVar.Target.Postprocessing) as Delegate;
                        if (del == null || !del.HasSubscriber(handler))
                        {
                            refVar.Target.Postprocessing.Changed += handler;
                            DoDebugLog($"Re:Fract : Camera \"{Name}\" subscribed to postprocessing state!");
                        }
                    }
                };
                // Whenever an existing variable starts, refresh the camera state. The camera state has to be update like all the time, otherwise it'll be reset
                if (camVar != null && CamName != null && CamName.StartsWith(DynVarCamKeyString))
                {
                    string[] splitName = CamName.Split('_');
                    if (splitName.Length == 3)
                    {
                        // Wait for any variable spaces and such to initialize
                        __instance.World.RunInUpdates(3, () => {
                            DoDebugLog("Re:Fract : Starting " + splitName[2]);
                            CameraHelperFunctions.RefreshCameraState(camVar, camVar.Reference.Target);
                            camVar.Reference.SyncElementChanged(camVar.Reference);
                        });
                    }
                }
            }
        }

        // Function that gets called whenever a dynamic value changes so it can set a post processing option on the camera
        public static void DynvarCamSetter<T>(DynamicVariableBase<T> __instance, DynamicVariableHandler<T> handler)
        {
            string Name = __instance.VariableName;

            //DoDebugLog("Re:Fract: DynamicVariableBase_Patch: " + Name + ": " + typeof(T).Name);
            if (Name != null && Name.StartsWith(DynVarKeyString))
            {
                T Value = __instance.DynamicValue;
                if (Value == null)
                    return;

                DynamicVariableSpace Space = handler.CurrentSpace;

                string[] camParams = Name.Split('_');
                if (camParams.Length == 4)
                {
                    string camName = camParams[1];
                    string componentName = camParams[2];
                    string paramName = camParams[3];
                    CameraHelperFunctions.SetCameraVariable(Space, camName, componentName, paramName, Value);
                }
                else if (camParams.Length == 3 && camParams[2] == "RemoveAlpha" && Value is bool enabled)
                {
                    string camName = camParams[1];
                    CameraHelperFunctions.SetRemoveAlpha(Space, camName, enabled);
                }
                else if (camParams.Length == 2 && camParams[1] == "RemoveAlpha" && Value is bool enabledGlobal)
                {
                    CameraHelperFunctions.SetRemoveAlphaGlobal(Space, enabledGlobal);
                }
                else
                {
                    Plugin.Log.LogWarning($"Re:Fract: Unrecognized variable format: {Name}. Expected Re.Fract_<CamName>_<Component>_<Param> or Re.Fract_<CamName>_RemoveAlpha");
                }
            }
        }
    }

}
