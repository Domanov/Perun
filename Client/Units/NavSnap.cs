using UnityEngine;
using UnityEngine.AI;
using static Perun.Client.View.Constants.Layers;

namespace Perun.Client.Units;

internal static class NavSnap
{
    private const float GroundProbeAbove = 1.5f;
    private const float GroundProbeDepth = 3f;
    private static int _groundMask;

    // The navmesh is baked a little off the colliders; where it runs under a floor or road (Ground Zero's streets over
    // the garage) a unit placed on it lands inside the collider and drops to the level below. The collider surface
    // straight above or below is used instead.
    public static Vector3 Grounded(Vector3 point)
    {
        if (_groundMask == 0)
        {
            _groundMask = LayerMask.GetMask(LayerTerrain, LayerHighPolyCollider, LayerLowPolyCollider);
        }
        return Physics.Raycast(point + Vector3.up * GroundProbeAbove, Vector3.down, out RaycastHit hit, GroundProbeDepth, _groundMask, QueryTriggerInteraction.Ignore)
            ? hit.point
            : point;
    }

    public static Vector3 Snap(Vector3 candidate, Vector3 fallback, float radius)
    {
        return NavMesh.SamplePosition(candidate, out NavMeshHit hit, radius, NavMesh.AllAreas) ? hit.position : fallback;
    }

    public static Vector3 WedgeSlot(Vector3 point, int index, Vector3 heading, float spacing, float radius)
    {
        if (index == 0)
        {
            return point;
        }
        return Snap(point + Formation.Wedge(index, spacing, heading), point, radius);
    }
}
