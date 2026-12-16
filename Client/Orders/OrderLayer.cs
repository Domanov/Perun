using System.Collections.Generic;
using System.Text;
using DrakiaXYZ.BigBrain.Brains;
using EFT;
using Perun.Client.Compat;
using UnityEngine;
using static Perun.Client.Orders.Constants.PerunOrderLayer;

namespace Perun.Client.Orders;

public class PerunOrderLayer : CustomLayer
{
    // Above every game and SAIN layer (SAIN's top one, its debug layer, is 99).
    public const int LayerPriority = 150;

    public static readonly List<string> Brains = new()
    {
        BrainArenaFighter, BrainAssault, BrainBigPipe, BrainBirdEye, BrainBoarSniper, BrainBossBoar, BrainBossBully, BrainBossGluhar, BrainBossKojaniy,
        BrainBossKolontay, BrainBossPartisan, BrainBossSanitar, BrainBossTest, BrainBossZryachiy, BrainCursAssault, BrainExUsec, BrainFlKlnAslt,
        BrainFlZraychiy, BrainFollowerBully, BrainFollowerGluharAssault, BrainFollowerGluharProtect, BrainFollowerGluharScout, BrainFollowerKojaniy,
        BrainFollowerSanitar, BrainHelperAgro, BrainInfectedAssault, BrainKilla, BrainKillaAgro, BrainKnight, BrainKolonSec, BrainMarksman, BrainObdolbs,
        BrainOni, BrainPMC, BrainPeaceZryachiy, BrainPmcBear, BrainPmcUsec, BrainPrizrakSt, BrainPrstEvent, BrainRavangeZryachiy, BrainSctPredvst,
        BrainSectantPriest, BrainSectantWarrior, BrainTagilla, BrainTagillaAgro, BrainTagillaFollower
    };

    public PerunOrderLayer(BotOwner botOwner, int priority) : base(botOwner, priority)
    {
    }

    public override string GetName() => BrainLayerOrder;

    public override bool IsActive()
    {
        if (!OrderService.TryGet(BotOwner, out MoveOrder order))
        {
            return false;
        }

        if (order.Defend)
        {
            return DefendActive(BotOwner, order);
        }

        return order.Forced || !InCombat(BotOwner);
    }

    private const float DefendLeash = 3f;
    private const float DefendRelease = 0.7f;

    // Defend lets the fight run while the bot stays inside the circle and takes over (forced) once it strays past the
    // leash, until it is well back inside, so it doesn't flicker at the edge.
    private static bool DefendActive(BotOwner bot, MoveOrder order)
    {
        Vector3 offset = bot.Position - order.Center;
        float distance = new Vector2(offset.x, offset.z).magnitude;
        if (distance > order.Radius + DefendLeash)
        {
            order.Returning = true;
        }
        else if (order.Returning && distance < order.Radius * DefendRelease)
        {
            order.Returning = false;
        }
        bool fighting = InCombat(bot);
        if (fighting != order.Fighting)
        {
            order.Fighting = fighting;
            if (Plugin.Verbose.Value)
            {
                Plugin.Log.LogInfo($"Defend: {bot.Profile?.Nickname} {(fighting ? "fights" : "is back on guard")}");
            }
        }
        return order.Returning || !fighting;
    }

    private const float CombatMemorySeconds = 4f;

    public override Action GetNextAction() => new(typeof(PerunMoveLogic), BrainReasonOrder);

    public override bool IsCurrentActionEnding() => !OrderService.TryGet(BotOwner, out _);

    public override void BuildDebugText(StringBuilder stringBuilder)
    {
        if (OrderService.TryGet(BotOwner, out MoveOrder order))
        {
            stringBuilder.AppendLine(string.Format(DumpOrder, order.Destination, order.Forced, order.Run));
        }
    }

    internal static bool InCombat(BotOwner bot)
    {
        BotMemory memory = bot.Memory;
        if (memory == null)
        {
            return false;
        }

        if (memory.IsUnderFire || SainCompat.TimeSinceSenseEnemy(bot) < CombatMemorySeconds)
        {
            return true;
        }

        EnemyInfo enemy = memory.GoalEnemy;
        return enemy != null && (enemy.IsVisible || Time.time - enemy.PersonalLastSeenTime < CombatMemorySeconds);
    }
}
