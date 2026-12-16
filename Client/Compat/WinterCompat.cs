using System;
using System.Collections.Generic;
using System.Reflection;
using EFT;
using HarmonyLib;
using Perun.Client.Mode;
using UnityEngine;
using static Perun.Client.Compat.Constants.WinterCompat;

namespace Perun.Client.Compat;

// Winter Outbreak streams its detailed snow, far snow and tree snow around GameWorld.MainPlayer: your parked character,
// not the bot you control, so the snow thins out once the body is far from it.
internal static class WinterCompat
{
    private static readonly string[] FollowedUpdates = { MethodUpdateSnowDepth, MethodUpdateFarSnow, MethodUpdateTreeSnow };

    public static void Enable()
    {
        Type plugin = AccessTools.TypeByName(TypeWinterPlugin);
        if (plugin == null)
        {
            return;
        }
        try
        {
            Harmony harmony = new(Plugin.Guid + HarmonyWinter);
            HarmonyMethod prefix = new(typeof(WinterCompat), nameof(FollowControlledBody));
            int hooked = 0;
            foreach (string name in FollowedUpdates)
            {
                MethodInfo method = AccessTools.Method(plugin, name);
                if (method == null)
                {
                    Plugin.Log.LogWarning($"Winter Outbreak: {name} wasn't found; that snow stays around your own character");
                    continue;
                }
                harmony.Patch(method, prefix: prefix);
                hooked++;
            }
            Plugin.Log.LogInfo($"Winter Outbreak: {hooked} snow update(s) follow the bot you control");
            HookUncover(harmony);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"Winter Outbreak: could not hook its snow updates: {ex.Message}");
        }
    }

    private const float UncoverInterval = 0.25f;
    private const int UncoverChecks = 16;

    private static FieldInfo _floorDecals;
    private static FieldInfo _hiddenDecals;
    private static FieldInfo _floorOverlays;
    private static FieldInfo _hiddenOverlays;
    private static MethodInfo _decalUnderSnow;
    private static MethodInfo _overlayUnderSnow;
    private static readonly object[] Args = new object[1];
    private static readonly Vector3[] Corners = new Vector3[8];
    private static int _decalCursor;
    private static int _overlayCursor;
    private static float _nextUncover;
    private static bool _uncoverBroken;
    private static object _checkedArea;
    private static readonly HashSet<Renderer> NotSurfaces = new();

    // The snow hides floor decals and flat decal-shader overlays it covers and gives them back only when the raid ends,
    // so once its detailed area moves on (with the bot you control, or behind the RTS camera) those spots show neither
    // the surface nor snow. Hidden ones no longer under snow are handed back to the snow's own list, which hides them
    // again if snow returns.
    private static void HookUncover(Harmony harmony)
    {
        Type area = AccessTools.TypeByName(TypeVoxelSnowArea);
        MethodInfo hide = area != null ? AccessTools.Method(area, MethodHideDecalsUnderSnow) : null;
        _floorDecals = area != null ? AccessTools.Field(area, FieldFloorDecals) : null;
        _hiddenDecals = area != null ? AccessTools.Field(area, FieldHiddenDecals) : null;
        _floorOverlays = area != null ? AccessTools.Field(area, FieldFloorOverlays) : null;
        _hiddenOverlays = area != null ? AccessTools.Field(area, FieldHiddenOverlays) : null;
        _decalUnderSnow = area != null ? AccessTools.Method(area, MethodIsUnderSnow, new[] { typeof(Transform) }) : null;
        _overlayUnderSnow = area != null ? AccessTools.Method(area, MethodIsOverlayUnderSnow, new[] { typeof(Bounds) }) : null;
        if (hide == null || _floorDecals == null || _hiddenDecals == null || _floorOverlays == null || _hiddenOverlays == null
            || _decalUnderSnow == null || _overlayUnderSnow == null)
        {
            Plugin.Log.LogWarning("Winter Outbreak: its decal hiding wasn't found; ground it uncovers may stay bare");
            return;
        }
        harmony.Patch(hide, postfix: new HarmonyMethod(typeof(WinterCompat), nameof(UncoverBareGround)));
        Plugin.Log.LogInfo("Winter Outbreak: road meshes stay drawn; ground it left bare is given back in RTS mode");
    }

    private static void UncoverBareGround(object __instance)
    {
        if (_uncoverBroken || Time.time < _nextUncover)
        {
            return;
        }
        _nextUncover = Time.time + UncoverInterval;
        try
        {
            int surfaces = KeepSurfaces(__instance);
            if (surfaces > 0 && Plugin.Verbose.Value)
            {
                Plugin.Log.LogInfo($"Winter Outbreak: gave back {surfaces} road or floor mesh(es) it took for decals");
            }
            if (!Plugin.Mode.Active)
            {
                return;
            }
            int decals = UncoverDecals(__instance);
            int overlays = UncoverOverlays(__instance);
            if ((decals > 0 || overlays > 0) && Plugin.Verbose.Value)
            {
                Plugin.Log.LogInfo($"Winter Outbreak: gave back {decals} decal(s) and {overlays} overlay(s) no longer under snow");
            }
        }
        catch (Exception ex)
        {
            _uncoverBroken = true;
            Plugin.Log.LogWarning($"Winter Outbreak: stopped giving back bare ground: {ex.GetBaseException().Message}");
        }
    }

    // Some maps draw whole road and floor meshes with a deferred decal shader (Ground Zero's roads: LOD0/LOD1 decal,
    // LOD2 opaque). The snow takes them for thin decals and hides a whole road once any part of it is under snow,
    // leaving holes wherever its snow doesn't reach. A decal-shader mesh whose LOD group also holds an opaque mesh is
    // the surface itself: it is shown and kept out of the snow's lists.
    private static int KeepSurfaces(object area)
    {
        if (!ReferenceEquals(area, _checkedArea))
        {
            _checkedArea = area;
            NotSurfaces.Clear();
        }
        int given = 0;
        if (_hiddenOverlays.GetValue(area) is List<Renderer> hidden)
        {
            for (int i = hidden.Count - 1; i >= 0; i--)
            {
                Renderer overlay = hidden[i];
                if (overlay != null && IsSurface(overlay))
                {
                    overlay.enabled = true;
                    hidden.RemoveAt(i);
                    given++;
                }
            }
        }
        if (_floorOverlays.GetValue(area) is List<Renderer> floor)
        {
            for (int i = floor.Count - 1; i >= 0; i--)
            {
                Renderer overlay = floor[i];
                if (overlay != null && IsSurface(overlay))
                {
                    floor.RemoveAt(i);
                }
            }
        }
        return given;
    }

    private static bool IsSurface(Renderer overlay)
    {
        if (NotSurfaces.Contains(overlay))
        {
            return false;
        }
        LODGroup group = overlay.GetComponentInParent<LODGroup>();
        if (group != null)
        {
            foreach (LOD lod in group.GetLODs())
            {
                foreach (Renderer other in lod.renderers)
                {
                    if (other != null && !UsesDecalShader(other))
                    {
                        return true;
                    }
                }
            }
        }
        NotSurfaces.Add(overlay);
        return false;
    }

    private static bool UsesDecalShader(Renderer renderer)
    {
        foreach (Material material in renderer.sharedMaterials)
        {
            if (material != null && material.shader != null && material.shader.name.StartsWith(ShaderDecalPrefix, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static int UncoverDecals(object area)
    {
        if (_hiddenDecals.GetValue(area) is not List<StaticDeferredDecal> hidden || _floorDecals.GetValue(area) is not List<StaticDeferredDecal> floor)
        {
            return 0;
        }
        int given = 0;
        for (int checks = 0; checks < UncoverChecks && hidden.Count > 0; checks++)
        {
            if (_decalCursor >= hidden.Count)
            {
                _decalCursor = 0;
            }
            StaticDeferredDecal decal = hidden[_decalCursor];
            if (decal != null)
            {
                Args[0] = decal.transform;
                if ((bool)_decalUnderSnow.Invoke(area, Args))
                {
                    _decalCursor++;
                    continue;
                }
                decal.enabled = true;
                floor.Add(decal);
                given++;
            }
            hidden.RemoveAt(_decalCursor);
        }
        Args[0] = null;
        return given;
    }

    private static int UncoverOverlays(object area)
    {
        if (_hiddenOverlays.GetValue(area) is not List<Renderer> hidden || _floorOverlays.GetValue(area) is not List<Renderer> floor)
        {
            return 0;
        }
        int given = 0;
        for (int checks = 0; checks < UncoverChecks && hidden.Count > 0; checks++)
        {
            if (_overlayCursor >= hidden.Count)
            {
                _overlayCursor = 0;
            }
            Renderer overlay = hidden[_overlayCursor];
            if (overlay != null)
            {
                Args[0] = WorldBounds(overlay);
                if ((bool)_overlayUnderSnow.Invoke(area, Args))
                {
                    _overlayCursor++;
                    continue;
                }
                overlay.enabled = true;
                floor.Add(overlay);
                given++;
            }
            hidden.RemoveAt(_overlayCursor);
        }
        Args[0] = null;
        return given;
    }

    // A disabled renderer reports no bounds, so they come from its mesh bounds.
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

    private static void FollowControlledBody(ref Player player)
    {
        Player body = Possession.Body;
        if (body != null)
        {
            player = body;
        }
    }
}
