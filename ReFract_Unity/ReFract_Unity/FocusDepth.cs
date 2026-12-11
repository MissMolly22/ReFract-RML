using System.Reflection;
using HarmonyLib;
using Renderite.Unity;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.PostProcessing;

namespace ReFract.Unity;

/// <summary>
/// RML port: puts unlit materials, nametags, badges and text into the depth that depth of field reads.
///
/// Depth of field (Post Processing v2) blurs each pixel by the camera depth texture. Unity only puts renderers with
/// a render queue up to 2500 in that texture, but Resonite draws every unlit material late (2550 opaque, 2750
/// cutout) and text, UI and alpha-blended materials at 3000 with depth writing off. Those pixels took the depth of
/// whatever was behind them, so a nametag next to an in-focus face came out as blurred as the far background.
///
/// For cameras with depth of field on, after everything is drawn and before post-processing runs, this redraws
/// those renderers into the depth texture (the resolved depth buffer; deferred cameras only) with depth writing on:
///  - anything past queue 2500 whose material already writes depth (opaque and cutout unlit, or ZWrite On), so the
///    depth texture matches what the scene already occludes with;
///  - text and UI shaders, which drop their see-through pixels themselves (text below its glyph edge, UI below
///    the material's alpha cutoff, raised here to <see cref="UiCutoff"/>), so only the letters and visible panels
///    count, not the empty space around them;
///  - alpha-blended unlit pictures with a texture (badges, icons), drawn with Resonite's cutout unlit shader, which
///    the engine half keeps loaded (FocusHelper) and drops pixels below the material's alpha cutoff.
/// Other transparent materials (glass, particles, additive glows) stay out, as before: they have no single depth.
/// Nothing changes for cameras without depth of field, or when the "Focus on unlit and text" setting is off.
/// </summary>
internal static class FocusDepth
{
    private const int LastDepthQueue = 2500;   // Unity's depth texture ends here
    private const int OverlayQueue = 4000;     // overlays draw over everything; their depth is meaningless
    private const float RefreshSeconds = 0.25f;
    private const float UiCutoff = 0.3f;
    private const float PictureCutoff = 0.5f;

    // Resonite ships each shader variant as its own shader, named "<shader>_<variant bits>".
    private static readonly string[] SelfClippingShaders = { "Text/Unlit", "UI/Text/Unlit", "UI/Unlit", "UI/CircleSegment" };
    private static readonly string[] UnlitShaders = { "Unlit" };

    private static readonly int ZWriteId = Shader.PropertyToID("_ZWrite");
    private static readonly int ZTestId = Shader.PropertyToID("_ZTest");
    private static readonly int CutoffId = Shader.PropertyToID("_Cutoff");
    private static readonly int DstBlendId = Shader.PropertyToID("_DstBlend");
    private static readonly int TexId = Shader.PropertyToID("_Tex");
    private static readonly int ScratchId = Shader.PropertyToID("_ReFractFocusScratch");

    private sealed class Entry
    {
        public Renderer Renderer = null!;
        public int SubMeshCount;
        public Material?[] DepthMaterials = Array.Empty<Material?>();
    }

    private static readonly Dictionary<Camera, CommandBuffer> _buffers = new();
    private static readonly Dictionary<Material, Material> _depthMaterials = new();
    private static readonly HashSet<Material> _seen = new();
    private static readonly List<Entry> _entries = new();
    private static readonly List<Material> _materials = new();
    private static readonly List<Camera> _deadCameras = new();
    private static readonly List<Material> _deadMaterials = new();
    private static readonly Plane[] _planes = new Plane[6];
    private static FieldInfo? _spacesField;
    private static float _nextRefresh;
    private static float _lastUsed = -100f;
    private static Shader? _clipShader;
    private static int _clipShaderId = -1;
    private static bool _errorLogged;

    private static bool Enabled => Plugin.BoundConfig.focusUnlitAndText.Value;

    public static void Init()
    {
        _spacesField = AccessTools.Field(typeof(RenderingManager), "_renderSpaces");
        if (_spacesField == null)
        {
            Debug.LogWarning("[Re:Fract] Focus on unlit and text: can't find the render spaces; turned off.");
            return;
        }
        Camera.onPreCull += OnPreCull;
    }

    public static void Tick()
    {
        // Only keep the renderer list fresh while a depth-of-field camera is drawing.
        if (Time.unscaledTime - _lastUsed > 2f || Time.unscaledTime < _nextRefresh) return;
        _nextRefresh = Time.unscaledTime + RefreshSeconds;
        Refresh();
    }

    private static void OnPreCull(Camera cam)
    {
        try
        {
            bool wanted = Enabled && _spacesField != null && HasDepthOfField(cam);
            _buffers.TryGetValue(cam, out var cmd);
            if (!wanted)
            {
                cmd?.Clear();
                return;
            }
            if (cmd == null)
            {
                cmd = new CommandBuffer { name = "ReFract focus depth" };
                cam.AddCommandBuffer(CameraEvent.AfterForwardAlpha, cmd);
                _buffers[cam] = cmd;
            }
            if (Time.unscaledTime - _lastUsed > 2f) Refresh();   // first use after a pause
            _lastUsed = Time.unscaledTime;
            Record(cam, cmd);
        }
        catch (Exception ex)
        {
            if (!_errorLogged) Debug.LogError($"[Re:Fract] Focus on unlit and text failed (logged once): {ex}");
            _errorLogged = true;
        }
    }

    private static bool HasDepthOfField(Camera cam)
    {
        // Only deferred cameras (Resonite's default) are handled: forward-only cameras have no resolved depth
        // buffer to add to, and stay as they were.
        if (cam.actualRenderingPath != RenderingPath.DeferredShading) return false;
        var child = cam.transform.Find("ReFract_Volume");
        if (child == null) return false;
        var volume = child.GetComponent<PostProcessVolume>();
        if (volume == null || !volume.isActiveAndEnabled || volume.profile == null) return false;
        if (!volume.profile.TryGetSettings(out DepthOfField dof) || !dof.active || !dof.enabled.value) return false;
        var layer = cam.GetComponent<PostProcessLayer>();
        return layer != null && layer.isActiveAndEnabled;
    }

    private static void Record(Camera cam, CommandBuffer cmd)
    {
        cmd.Clear();
        // Deferred cameras keep the depth texture as the resolved depth buffer. Bind it as the depth target
        // with a throwaway colour target, so the redraw only adds depth.
        cmd.GetTemporaryRT(ScratchId, -1, -1, 0, FilterMode.Point, RenderTextureFormat.R8);
        cmd.SetRenderTarget(new RenderTargetIdentifier(ScratchId), new RenderTargetIdentifier(BuiltinRenderTextureType.ResolvedDepth));

        GeometryUtility.CalculateFrustumPlanes(cam, _planes);
        int mask = cam.cullingMask;
        foreach (var e in _entries)
        {
            var r = e.Renderer;
            if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
            if ((mask & (1 << r.gameObject.layer)) == 0) continue;
            if (r.shadowCastingMode == ShadowCastingMode.ShadowsOnly) continue;
            if (!GeometryUtility.TestPlanesAABB(_planes, r.bounds)) continue;
            for (int i = 0; i < e.DepthMaterials.Length; i++)
            {
                var m = e.DepthMaterials[i];
                if (m == null) continue;
                // Extra material slots draw the last submesh again, as Unity does.
                cmd.DrawRenderer(r, m, Math.Min(i, e.SubMeshCount - 1), 0);
            }
        }
        cmd.ReleaseTemporaryRT(ScratchId);
        cmd.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
    }

    /// <summary>Rebuilds the list of renderers to redraw and brings their depth materials up to date.</summary>
    private static void Refresh()
    {
        _entries.Clear();
        _seen.Clear();
        if (_clipShader == null) FindClipShader();
        if (_spacesField?.GetValue(RenderingManager.Instance) is not Dictionary<int, RenderSpace> spaces) return;
        foreach (var space in spaces.Values)
        {
            if (space == null || !space.IsActive || space.IsOverlay) continue;
            var meshes = space.Meshes;
            for (int i = 0; i < meshes.RenderableCount; i++)
            {
                var r = meshes[i]?.Renderer;
                if (r == null) continue;
                var filter = meshes[i].Filter;
                Consider(r, filter != null && filter.sharedMesh != null ? filter.sharedMesh.subMeshCount : 0);
            }
            var skinned = space.SkinnedMeshes;
            for (int i = 0; i < skinned.RenderableCount; i++)
            {
                var r = skinned[i]?.Renderer;
                if (r == null) continue;
                Consider(r, r.sharedMesh != null ? r.sharedMesh.subMeshCount : 0);
            }
        }

        // Drop copies of materials that went away or no longer qualify.
        foreach (var pair in _depthMaterials)
            if (pair.Key == null || !_seen.Contains(pair.Key)) _deadMaterials.Add(pair.Key!);
        foreach (var m in _deadMaterials)
        {
            if (_depthMaterials.TryGetValue(m, out var copy)) UnityEngine.Object.Destroy(copy);
            _depthMaterials.Remove(m);
        }
        _deadMaterials.Clear();

        foreach (var pair in _buffers)
            if (pair.Key == null) _deadCameras.Add(pair.Key!);
        foreach (var c in _deadCameras) _buffers.Remove(c);
        _deadCameras.Clear();
    }

    private static void Consider(Renderer r, int subMeshCount)
    {
        if (subMeshCount <= 0 || !r.enabled) return;
        r.GetSharedMaterials(_materials);
        Material?[]? slots = null;
        for (int i = 0; i < _materials.Count; i++)
        {
            var depth = DepthMaterial(_materials[i]);
            if (depth == null) continue;
            slots ??= new Material?[_materials.Count];
            slots[i] = depth;
        }
        if (slots != null) _entries.Add(new Entry { Renderer = r, SubMeshCount = subMeshCount, DepthMaterials = slots });
    }

    private static Material? DepthMaterial(Material m)
    {
        if (m == null || m.shader == null) return null;
        int queue = m.renderQueue;
        if (queue <= LastDepthQueue || queue >= OverlayQueue) return null;

        // Which shader draws this material's depth: its own if it writes depth or clips itself; for alpha-blended
        // textured unlit (badges, icons), the cutout unlit shader, which drops pixels below the alpha cutoff.
        Shader target;
        bool selfClipping = false;
        if (m.HasProperty(ZWriteId) && m.GetFloat(ZWriteId) >= 0.5f) target = m.shader;
        else if (selfClipping = IsShader(m.shader.name, SelfClippingShaders)) target = m.shader;
        else if (_clipShader != null && IsAlphaPicture(m)) target = _clipShader;
        else return null;

        bool fresh = _seen.Add(m);
        if (!_depthMaterials.TryGetValue(m, out var copy))
        {
            copy = new Material(m) { name = "ReFract focus depth" };
            _depthMaterials[m] = copy;
        }
        else if (!fresh)
        {
            return copy;
        }
        else
        {
            // Once per refresh: follow the original's textures and colours.
            copy.CopyPropertiesFromMaterial(m);
            copy.shaderKeywords = m.shaderKeywords;
        }
        if (copy.shader != target) copy.shader = target;
        copy.SetFloat(ZWriteId, 1f);
        copy.SetFloat(ZTestId, (float)CompareFunction.LessEqual);
        if (target == _clipShader)
        {
            float cutoff = m.HasProperty(CutoffId) ? m.GetFloat(CutoffId) : PictureCutoff;
            copy.SetFloat(CutoffId, cutoff < 0.05f || cutoff > 0.95f ? PictureCutoff : cutoff);
        }
        else if (selfClipping && copy.HasProperty(CutoffId))
        {
            copy.SetFloat(CutoffId, Mathf.Max(copy.GetFloat(CutoffId), UiCutoff));
        }
        return copy;
    }

    /// <summary>An alpha-blended (normal or premultiplied, not additive) unlit material with a texture.</summary>
    private static bool IsAlphaPicture(Material m)
    {
        if (!IsShader(m.shader.name, UnlitShaders)) return false;
        if (!m.HasProperty(DstBlendId) || (int)m.GetFloat(DstBlendId) != (int)BlendMode.OneMinusSrcAlpha) return false;
        return m.HasProperty(TexId) && m.GetTexture(TexId) != null;
    }

    /// <summary>Takes the renderer asset id of the cutout unlit shader, which the engine half keeps loaded.</summary>
    public static void SetClipShader(int assetId)
    {
        if (assetId == _clipShaderId && _clipShader != null) return;
        _clipShaderId = assetId;
        _clipShader = null;
        FindClipShader();
    }

    private static void FindClipShader()
    {
        if (_clipShader != null || _clipShaderId < 0) return;
        _clipShader = RenderingManager.Instance.Shaders.GetAsset(_clipShaderId)?.UnityShader;
        if (_clipShader != null) Debug.Log($"[Re:Fract] Focus on unlit and text: badges use '{_clipShader.name}'.");
    }

    private static bool IsShader(string shaderName, string[] names)
    {
        int cut = shaderName.LastIndexOf('_');
        int len = cut > 0 ? cut : shaderName.Length;
        foreach (var name in names)
            if (len == name.Length && string.CompareOrdinal(shaderName, 0, name, 0, len) == 0) return true;
        return false;
    }
}
