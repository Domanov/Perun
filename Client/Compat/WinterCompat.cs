using System;
using System.Reflection;
using EFT;
using HarmonyLib;
using Perun.Client.Mode;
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
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"Winter Outbreak: could not hook its snow updates: {ex.Message}");
        }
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
