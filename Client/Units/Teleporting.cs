using System;
using System.Collections.Generic;
using System.Reflection;
using EFT;
using HarmonyLib;
using Perun.Client.Mode;
using Perun.Client.Orders;
using UnityEngine;
using static Perun.Client.Units.Constants.Teleporting;

namespace Perun.Client.Units;

internal static class Teleporting
{
    private const float SnapRadius = 2f;
    private const float SlotLift = 0.1f;

    private static readonly FieldInfo LinkedFromField = Mode.Reflect.Field(Mode.Feature.TeleportHold, typeof(BotMover), FieldPrevSuccessLinkedFrom);
    private static readonly List<Player> Buffer = new();

    // With a yaw the units land in the spawn wedge facing that way, in the order given (the HUD preview draws the same);
    // without one they ring the point, nearest first.
    public static int Teleport(IReadOnlyList<Player> units, Vector3 point, float? yaw = null, float spacing = 0f)
    {
        Buffer.Clear();
        for (int i = 0; i < units.Count; i++)
        {
            Player unit = units[i];
            if (unit != null && unit.HealthController != null && unit.HealthController.IsAlive && !ReferenceEquals(unit, Possession.Body))
            {
                Buffer.Add(unit);
            }
        }

        if (yaw == null)
        {
            Buffer.Sort((a, b) => (a.Position - point).sqrMagnitude.CompareTo((b.Position - point).sqrMagnitude));
        }
        Vector3 heading = Formation.Heading(yaw ?? 0f);
        OrderService.Halt(Buffer);
        int moved = 0;
        for (int i = 0; i < Buffer.Count; i++)
        {
            Player unit = Buffer[i];
            Vector3 slot = NavSnap.Grounded(yaw == null ? OrderService.Slot(point, i) : NavSnap.WedgeSlot(point, i, heading, spacing, SnapRadius)) + Vector3.up * SlotLift;
            if (unit.IsAI || unit.IsYourPlayer)
            {
                if (Place(unit, slot))
                {
                    if (yaw != null)
                    {
                        Face(unit, yaw.Value, heading);
                    }
                    moved++;
                }
            }
            else if (PerunNetwork.TeleportRemote != null && unit.ProfileId != null)
            {
                PerunNetwork.TeleportRemote(unit.ProfileId, slot);
                moved++;
            }
        }
        Buffer.Clear();
        return moved;
    }

    // A bot's steering turns its body toward its look target every frame, so the target has to point the same way.
    private static void Face(Player player, float yaw, Vector3 heading)
    {
        try
        {
            player.Rotation = new Vector2(yaw, 0f);
            BotOwner bot = player.AIData?.BotOwner;
            if (bot != null && !bot.IsDead)
            {
                bot.Steering?.LookToDirection(heading);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"Teleport: could not turn {player.Profile?.Nickname}: {ex.Message}");
        }
    }

    public static bool Place(Player player, Vector3 position)
    {
        try
        {
            BotOwner bot = player.AIData?.BotOwner;
            if (bot != null && !bot.IsDead && bot.Mover != null)
            {
                bot.Mover.Stop();
                LinkedFromField?.SetValue(bot.Mover, position);
                bot.Mover.Teleport(position);
                WorldPause.MoveFrozen(bot, position);
            }
            else
            {
                player.Teleport(position);
            }
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"Teleport failed for {player.Profile?.Nickname}: {ex.Message}");
            return false;
        }
    }
}
