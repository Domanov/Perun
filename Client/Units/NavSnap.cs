using UnityEngine;
using UnityEngine.AI;

namespace Perun.Client.Units;

internal static class NavSnap
{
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
