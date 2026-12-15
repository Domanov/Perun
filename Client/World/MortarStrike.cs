using System;
using System.Threading.Tasks;
using CommonAssets.Scripts.ArtilleryShelling;
using UnityEngine;
using static Perun.Client.World.Constants.MortarStrike;

namespace Perun.Client.World;

internal readonly struct MortarSettings
{
    public readonly float Area;
    public readonly int Rounds;
    public readonly int ShellsPerRound;
    public readonly float Delay;

    public MortarSettings(float area, int rounds, int shellsPerRound, float delay)
    {
        Area = area;
        Rounds = rounds;
        ShellsPerRound = shellsPerRound;
        Delay = delay;
    }
}

// Uses the game's own called shelling (the flare strike): the host's controller exists only on maps whose globals
// carry an artillery config, and Fika sends its shells to the clients by itself.
internal static class MortarStrike
{
    public const float MinArea = 20f;
    public const float MaxArea = 130f;
    public const int MaxRounds = 10;
    public const int MaxShellsPerRound = 15;
    public const float MaxDelay = 30f;

    private static int _strikes;

    public static bool Available => TryGetCalledZone(out _, out _);

    public static bool Call(Vector3 point, MortarSettings settings)
    {
        if (!TryGetCalledZone(out ArtilleryShellingControllerServer controller, out ArtilleryShellingZone zone))
        {
            return false;
        }

        try
        {
            float area = Mathf.Clamp(settings.Area, MinArea, MaxArea);
            zone.ID = zone.ID + NameZoneSuffix + ++_strikes;
            zone.Center = point;
            zone.Rotate = 0f;
            zone.GridStep = new Vector2(area / Mathf.Max(1f, zone.Points.x), area / Mathf.Max(1f, zone.Points.y));
            zone.ShellingRounds = Mathf.Clamp(settings.Rounds, 1, MaxRounds);
            zone.ShotCount = Mathf.Clamp(settings.ShellsPerRound, 1, MaxShellsPerRound);
            controller.FindShellingPointsByMapGeometryForZone(ref zone);
            Observe(controller.StartEventShelling(zone, Mathf.Clamp(settings.Delay, 0f, MaxDelay)), zone.ID);
            Plugin.Log.LogInfo($"Mortar strike {zone.ID} at {point}: {area:0} m, {zone.ShellingRounds}x{zone.ShotCount}, {settings.Delay:0} s delay, {zone.PointsWorldPositions?.Length ?? 0} points");
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"Mortar strike failed: {ex.Message}");
            return false;
        }
    }

    private static async void Observe(Task shelling, string id)
    {
        try
        {
            await shelling;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"Mortar strike {id} stopped: {ex.Message}");
        }
    }

    public static void SetPaused(bool paused)
    {
        ArtilleryShellingControllerServer controller = ArtilleryShellingControllerServer.Instance;
        if (controller != null)
        {
            controller.SetPauseState(paused);
        }
    }

    private static bool TryGetCalledZone(out ArtilleryShellingControllerServer controller, out ArtilleryShellingZone zone)
    {
        zone = default;
        controller = ArtilleryShellingControllerServer.Instance;
        ArtilleryShellingZone[] zones = controller?._currentMapConfiguration.ShellingZones;
        if (zones == null)
        {
            return false;
        }

        for (int i = 0; i < zones.Length; i++)
        {
            if (zones[i].UseInCalledShelling)
            {
                zone = zones[i];
                return true;
            }
        }
        return false;
    }
}
