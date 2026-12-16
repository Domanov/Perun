using System.Collections.Generic;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace Perun.Client.Orders;

internal enum ItemOrderKind
{
    Heal,
    Grenade
}

internal sealed class ItemOrder
{
    public ItemOrderKind Kind;
    public float IssuedAt;
    public bool Started;
    public int Applied;
    public Vector3 Target;
}

internal enum GrenadeResult
{
    Thrown,
    NoGrenade,
    OutOfReach
}

// Heal and grenade orders: the bot uses what it carries, through the game's own first-aid and grenade controllers.
internal static class ItemOrders
{
    private const float PruneInterval = 0.5f;

    // The game's throw planner tries one arc per call; a few are tried so walls and ceilings rule out fewer throws.
    private static readonly AIGreandeAng[] ThrowAngles = { AIGreandeAng.ang45, AIGreandeAng.ang25, AIGreandeAng.ang65, AIGreandeAng.ang15 };

    private static readonly Dictionary<BotOwner, ItemOrder> Orders = new();
    private static readonly List<BotOwner> Gone = new();
    private static readonly List<BotOwner> Candidates = new();
    private static GameWorld _world;
    private static float _nextPrune;
    private static Vector3 _throwPoint;

    private static readonly System.Comparison<BotOwner> ByThrowDistance = (a, b) =>
        (a.Position - _throwPoint).sqrMagnitude.CompareTo((b.Position - _throwPoint).sqrMagnitude);

    public static bool TryGet(BotOwner bot, out ItemOrder order) => Orders.TryGetValue(bot, out order);

    public static bool HasMeds(BotOwner bot)
    {
        BotMedecine medecine = bot?.Medecine;
        return medecine != null && (medecine.FirstAid.HaveSmth2Use || medecine.SurgicalKit.HaveSmth2Use);
    }

    public static bool HasGrenade(BotOwner bot) => bot?.WeaponManager?.Grenades != null && bot.WeaponManager.Grenades.HaveGrenade;

    public static int Heal(IList<Player> units)
    {
        int count = 0;
        foreach (Player unit in units)
        {
            BotOwner bot = Usable(unit);
            if (bot == null || !HasMeds(bot) || bot.Medecine.Using)
            {
                continue;
            }

            Orders[bot] = new ItemOrder { Kind = ItemOrderKind.Heal, IssuedAt = Time.time };
            count++;
        }
        return count;
    }

    // One grenade per order, from the nearest unit that has one and an arc to the point.
    public static GrenadeResult Throw(IList<Player> units, Vector3 point)
    {
        Candidates.Clear();
        foreach (Player unit in units)
        {
            BotOwner bot = Usable(unit);
            if (bot != null && HasGrenade(bot) && !bot.WeaponManager.Grenades.ThrowindNow && !bot.Medecine.Using)
            {
                Candidates.Add(bot);
            }
        }
        if (Candidates.Count == 0)
        {
            return GrenadeResult.NoGrenade;
        }

        _throwPoint = point;
        Candidates.Sort(ByThrowDistance);
        foreach (BotOwner bot in Candidates)
        {
            AIGreanageThrowData data = PlanThrow(bot, point);
            if (data == null)
            {
                continue;
            }

            Orders[bot] = new ItemOrder { Kind = ItemOrderKind.Grenade, IssuedAt = Time.time, Target = point };
            bot.WeaponManager.Grenades.SetThrowData(data);
            Candidates.Clear();
            return GrenadeResult.Thrown;
        }
        Candidates.Clear();
        return GrenadeResult.OutOfReach;
    }

    private static AIGreanageThrowData PlanThrow(BotOwner bot, Vector3 point)
    {
        BotGrenadeController grenades = bot.WeaponManager.Grenades;
        var settings = bot.Settings.FileSettings.Grenade;
        foreach (AIGreandeAng angle in ThrowAngles)
        {
            AIGreanageThrowData data = AIGrenadeHelper.CanThrowGrenade2(grenades.StartThrow, point, grenades.MaxPower, angle,
                settings.MIN_THROW_GRENADE_DIST_SQRT, settings.MIN_THROW_DIST_PERCENT_0_1);
            if (data != null && data.CanThrow)
            {
                return data;
            }
        }
        return null;
    }

    public static void GrenadeTargets(List<Vector3> throwers, List<Vector3> targets)
    {
        throwers.Clear();
        targets.Clear();
        foreach (KeyValuePair<BotOwner, ItemOrder> entry in Orders)
        {
            if (entry.Value.Kind == ItemOrderKind.Grenade && entry.Key != null)
            {
                throwers.Add(entry.Key.Position);
                targets.Add(entry.Value.Target);
            }
        }
    }

    public static void Finish(BotOwner bot) => Orders.Remove(bot);

    public static int Cancel(IList<Player> units)
    {
        int count = 0;
        foreach (Player unit in units)
        {
            BotOwner bot = unit != null ? unit.AIData?.BotOwner : null;
            if (bot != null && Orders.Remove(bot))
            {
                count++;
            }
        }
        return count;
    }

    public static void Tick()
    {
        if (Orders.Count == 0 && _world == null)
        {
            return;
        }

        float now = Time.unscaledTime;
        if (now < _nextPrune)
        {
            return;
        }
        _nextPrune = now + PruneInterval;

        GameWorld world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
        if (world != _world)
        {
            _world = world;
            Orders.Clear();
            return;
        }

        Gone.Clear();
        foreach (BotOwner bot in Orders.Keys)
        {
            if (bot == null || bot.IsDead || !OrderService.IsAlive(bot.GetPlayer))
            {
                Gone.Add(bot);
            }
        }
        foreach (BotOwner bot in Gone)
        {
            Orders.Remove(bot);
        }
        Gone.Clear();
    }

    public static void Clear() => Orders.Clear();

    private static BotOwner Usable(Player unit)
    {
        BotOwner bot = unit != null ? unit.AIData?.BotOwner : null;
        return bot != null && !bot.IsDead && OrderService.IsAlive(bot.GetPlayer) ? bot : null;
    }
}
