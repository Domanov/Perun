using System.Collections.Generic;
using System.Reflection;
using System.Text;
using BepInEx.Bootstrap;
using HarmonyLib;
using Perun.Client.Mode;
using Perun.Client.View;
using UnityEngine;
using static Perun.Client.Compat.Constants.RenderProbe;

namespace Perun.Client.Compat;

// Verbose-only: names every renderer around the point under the cursor and what keeps it from drawing, to tell the
// game's culling, the RTS camera and other mods apart when level geometry goes missing.
internal static class RenderProbe
{
    private const float ProbeRadius = 2f;
    private const float ProbeHeight = 4f;
    private const int MaxRenderers = 60;
    private const int PathDepth = 4;
    private const float ProbeRange = 500f;
    private static readonly Vector3 ViewportCentre = new(0.5f, 0.5f, 0f);
    private static readonly HashSet<StaticDeferredDecal> WinterHiddenDecals = new();

    private static readonly HashSet<Renderer> WinterHidden = new();
    private static readonly StringBuilder Builder = new();
    private static readonly Vector3[] Corners = new Vector3[8];

    public static void Tick(PerunMode mode)
    {
        if (!Plugin.Verbose.Value || !mode.Active || !Plugin.ProbeKey.Value.IsDown())
        {
            return;
        }
        if (mode.Controlling)
        {
            Camera eyes = Camera.main;
            if (eyes == null || !Physics.Raycast(eyes.ViewportPointToRay(ViewportCentre), out RaycastHit hit, ProbeRange, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                Plugin.Log.LogInfo("Probe: no ground at the screen centre");
                return;
            }
            Probe(hit.point, eyes);
            return;
        }
        CursorPicker picker = mode.Picker;
        if (!picker.HasGround)
        {
            Plugin.Log.LogInfo("Probe: no ground under the cursor");
            return;
        }
        Probe(picker.Ground, mode.ViewCamera);
    }

    private static void Probe(Vector3 point, Camera camera)
    {
        string winter = ReadWinterHidden();
        Bounds area = new(point, new Vector3(ProbeRadius * 2f, ProbeHeight * 2f, ProbeRadius * 2f));
        Plugin.Log.LogInfo($"Probe at {point}: camera {(camera != null ? camera.name : LabelNone)}, {winter}");

        int found = 0;
        int blocked = 0;
        foreach (Renderer renderer in Resources.FindObjectsOfTypeAll<Renderer>())
        {
            if (renderer == null || !renderer.gameObject.scene.IsValid() || !area.Intersects(WorldBounds(renderer)))
            {
                continue;
            }
            found++;
            string reason = Blocker(renderer, camera);
            if (reason != null)
            {
                blocked++;
            }
            if (found > MaxRenderers)
            {
                continue;
            }
            Builder.Clear().Append(reason ?? LabelDrawn).Append(" | ");
            AppendPath(renderer.transform);
            Material material = renderer.sharedMaterial;
            Builder.Append(" | layer ").Append(LayerMask.LayerToName(renderer.gameObject.layer))
                .Append(" | shader ").Append(material != null && material.shader != null ? material.shader.name : LabelNone);
            Plugin.Log.LogInfo($"Probe: {Builder}");
        }
        Plugin.Log.LogInfo($"Probe: {found} renderer(s) within {ProbeRadius} m, {blocked} not drawn");

        int decals = 0;
        foreach (StaticDeferredDecal decal in Resources.FindObjectsOfTypeAll<StaticDeferredDecal>())
        {
            if (decal == null || !decal.gameObject.scene.IsValid() || !area.Contains(decal.transform.position) || ++decals > MaxRenderers)
            {
                continue;
            }
            Builder.Clear().Append(WinterHiddenDecals.Contains(decal) ? ReasonWinter : decal.isActiveAndEnabled ? LabelDrawn : ReasonRendererOff).Append(" | decal ");
            AppendPath(decal.transform);
            Plugin.Log.LogInfo($"Probe: {Builder}");
        }
    }

    private static string Blocker(Renderer renderer, Camera camera)
    {
        GameObject gameObject = renderer.gameObject;
        if (!gameObject.activeInHierarchy)
        {
            Transform inactive = gameObject.transform;
            while (inactive.parent != null && !inactive.parent.gameObject.activeInHierarchy)
            {
                inactive = inactive.parent;
            }
            return ReasonInactive + inactive.name;
        }
        if (WinterHidden.Contains(renderer))
        {
            return ReasonWinter;
        }
        if (!renderer.enabled)
        {
            return ReasonRendererOff;
        }
        if (renderer.forceRenderingOff)
        {
            return ReasonForcedOff;
        }
        LODGroup lod = renderer.GetComponentInParent<LODGroup>();
        if (lod != null && !lod.enabled)
        {
            return ReasonLodOff + lod.name;
        }
        if (camera != null && (camera.cullingMask & (1 << gameObject.layer)) == 0)
        {
            return ReasonLayer;
        }
        return null;
    }

    private static Bounds WorldBounds(Renderer renderer)
    {
        Bounds local = renderer.localBounds;
        Matrix4x4 matrix = renderer.transform.localToWorldMatrix;
        Vector3 min = local.min;
        Vector3 max = local.max;
        for (int i = 0; i < 8; i++)
        {
            Corners[i] = matrix.MultiplyPoint3x4(new Vector3((i & 1) == 0 ? min.x : max.x, (i & 2) == 0 ? min.y : max.y, (i & 4) == 0 ? min.z : max.z));
        }
        Bounds world = new(Corners[0], Vector3.zero);
        for (int i = 1; i < 8; i++)
        {
            world.Encapsulate(Corners[i]);
        }
        return world;
    }

    private static void AppendPath(Transform transform)
    {
        int start = Builder.Length;
        for (int depth = 0; transform != null && depth < PathDepth; depth++, transform = transform.parent)
        {
            Builder.Insert(start, depth == 0 ? transform.name : transform.name + "/");
        }
    }

    private static string ReadWinterHidden()
    {
        WinterHidden.Clear();
        WinterHiddenDecals.Clear();
        if (!Chainloader.PluginInfos.TryGetValue(GuidWinter, out BepInEx.PluginInfo info) || info.Instance == null)
        {
            return LabelWinterAbsent;
        }
        object snow = AccessTools.Field(info.Instance.GetType(), FieldVoxelSnow)?.GetValue(info.Instance);
        if (snow == null)
        {
            return LabelWinterNoSnow;
        }
        if (AccessTools.Field(snow.GetType(), FieldHiddenOverlays)?.GetValue(snow) is List<Renderer> hidden)
        {
            foreach (Renderer renderer in hidden)
            {
                if (renderer != null)
                {
                    WinterHidden.Add(renderer);
                }
            }
        }
        if (AccessTools.Field(snow.GetType(), FieldHiddenDecals)?.GetValue(snow) is List<StaticDeferredDecal> decals)
        {
            foreach (StaticDeferredDecal decal in decals)
            {
                if (decal != null)
                {
                    WinterHiddenDecals.Add(decal);
                }
            }
        }
        return string.Format(LabelWinterHidden, WinterHidden.Count, WinterHiddenDecals.Count);
    }
}
