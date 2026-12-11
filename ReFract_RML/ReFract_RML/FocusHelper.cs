using System.Runtime.CompilerServices;
using Elements.Core;
using FrooxEngine;
using HarmonyLib;

namespace ReFract;

/// <summary>
/// RML port, for "Focus on unlit and text": gives the renderer a shader that cuts out see-through pixels, so it can
/// put alpha-blended unlit pictures (nametag badges, icons) into the depth that depth of field reads.
///
/// Resonite loads each version of a shader separately, only when a material needs it, and the alpha-blended unlit
/// version never cuts anything out. The cutout version with a texture does: it drops pixels below the material's
/// alpha cutoff. This keeps one tiny local material in Userspace (never synced or saved, gone with the mod) set
/// to cutout with a texture, so that version stays loaded, and tells the renderer its id. The renderer then draws
/// badges' depth with it, using each badge's own texture.
/// </summary>
internal static class FocusHelper
{
    public const string MessageId = "FocusClipShader";

    private static UnlitMaterial? _material;
    private static int _sentId = -1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Start()
    {
        Task.Run(async () =>
        {
            try
            {
                World? world = null;
                for (int i = 0; i < 600 && (world = Userspace.UserspaceWorld) == null; i++) await Task.Delay(1000);
                if (world == null) return;
                world.RunSynchronously(() => Create(world));

                // Send the shader id once it is loaded, again if it ever changes, and a few times early on in case the
                // renderer side wasn't listening yet.
                int sends = 0;
                while (!world.IsDisposed)
                {
                    await Task.Delay(sends < 3 ? 5000 : 30000);
                    int id = LoadedShaderId();
                    if (id < 0) continue;
                    if (id != _sentId || sends < 3)
                    {
                        Plugin._messenger?.SendValue(MessageId, id);
                        if (id != _sentId) ReFractMod.LogMsg($"Re:Fract: cutout shader for focus depth is renderer asset {id}.");
                        _sentId = id;
                        sends++;
                    }
                }
            }
            catch (Exception ex)
            {
                ReFractMod.LogWarn($"Re:Fract focus helper stopped: {ex.Message}");
            }
        });
    }

    private static void Create(World world)
    {
        var slot = world.RootSlot.AddSlot("ReFract focus helper", persistent: false);
        // Tiny and far away: it only has to be in use, not seen.
        slot.LocalPosition = new float3(0f, -10000f, 0f);
        slot.LocalScale = float3.One * 0.0001f;
        var texture = slot.AttachComponent<SolidColorTexture>();
        var material = slot.AttachComponent<UnlitMaterial>();
        material.BlendMode.Value = BlendMode.Cutout;
        material.Texture.Target = texture;
        var mesh = slot.AttachComponent<QuadMesh>();
        var renderer = slot.AttachComponent<MeshRenderer>();
        renderer.Mesh.Target = mesh;
        renderer.Materials.Add(material);
        _material = material;
    }

    private static int LoadedShaderId()
    {
        var material = _material;
        if (material == null || material.IsDestroyed) return -1;
        var shader = Traverse.Create(material).Field("requestedVariantShader").GetValue<FrooxEngine.Shader>();
        return shader != null && shader.LoadState == AssetLoadState.FullyLoaded ? shader.AssetId : -1;
    }
}
