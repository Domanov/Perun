using System.Collections.Generic;
using Comfort.Common;
using EFT;
using Perun.Client.Units;
using UnityEngine;

namespace Perun.Client.Orders;

internal enum OrderStance
{
    Stand,
    Crouch,
    Prone
}

internal sealed class MoveOrder
{
    public Vector3 Destination;
    public bool Run;
    public bool Forced;
    // Patrol: Destination walks this route; Loop restarts it at the end instead of completing the order.
    public Vector3[] Route;
    public int RouteIndex;
    public bool Loop;
    // Follow: Destination tracks this unit and the order never completes on arrival.
    public Player Follow;
    public int FollowIndex;
    public float BestDistance = float.MaxValue;
    public float LastProgressAt;
    public int Repaths;
    public bool TakeoverReported;
    // Defend: Destination is the bot's post inside the circle; the order never completes on arrival.
    public bool Defend;
    public Vector3 Center;
    public float Radius;
    public bool Returning;
    public bool Fighting;
    public readonly HashSet<BotOwner> Escorted = new();
}

internal static class OrderService
{
    private const float Spacing = 1.6f;
    private const float SnapRadius = 2f;
    private const float PruneInterval = 0.5f;

    private static readonly Dictionary<BotOwner, MoveOrder> Orders = new();
    // A leader's finished order, kept for his followers still on their way to their places (EscortLayer).
    private static readonly Dictionary<BotOwner, MoveOrder> Escorts = new();
    private static readonly Dictionary<BotOwner, OrderStance> Stances = new();
    private static readonly List<BotOwner> Gone = new();
    private static GameWorld _world;
    private static float _nextPrune;

    public static int Count => Orders.Count;

    public static void CopyTo(List<PerunOrderInfo> target)
    {
        foreach (KeyValuePair<BotOwner, MoveOrder> entry in Orders)
        {
            BotOwner bot = entry.Key;
            if (bot == null || bot.Profile == null)
            {
                continue;
            }

            target.Add(new PerunOrderInfo
            {
                ProfileId = bot.Profile.Id,
                Destination = entry.Value.Destination,
                Run = entry.Value.Run,
                Forced = entry.Value.Forced
            });
        }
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
        CheckWorld();
        if (Plugin.Verbose.Value)
        {
            ReportTakeovers();
        }
    }

    // Names whichever layer still runs a bot that its order should be driving, once per order.
    private static void ReportTakeovers()
    {
        foreach (KeyValuePair<BotOwner, MoveOrder> entry in Orders)
        {
            BotOwner bot = entry.Key;
            MoveOrder order = entry.Value;
            if (order.TakeoverReported || (!order.Forced && !order.Returning && PerunOrderLayer.InCombat(bot)) || ItemOrders.TryGet(bot, out _))
            {
                continue;
            }

            string layer = DrakiaXYZ.BigBrain.Brains.BrainManager.GetActiveLayerName(bot);
            if (layer != Constants.PerunOrderLayer.BrainLayerOrder)
            {
                order.TakeoverReported = true;
                Plugin.Log.LogInfo($"Order: {bot.Profile?.Nickname} is run by layer '{layer}' instead of its order");
            }
        }
    }

    public static bool TryGet(BotOwner bot, out MoveOrder order)
    {
        if (bot != null && Orders.TryGetValue(bot, out order))
        {
            return true;
        }

        order = null;
        return false;
    }

    public static bool TryGetEscort(BotOwner leader, out MoveOrder order)
    {
        order = null;
        return leader != null && (Orders.TryGetValue(leader, out order) || Escorts.TryGetValue(leader, out order));
    }

    public static int Move(IList<Player> units, Vector3 point, bool run, bool forced)
    {
        CheckWorld();
        List<BotOwner> bots = new();
        foreach (Player unit in units)
        {
            BotOwner bot = unit != null ? unit.AIData?.BotOwner : null;
            if (bot != null && IsAlive(unit))
            {
                bots.Add(bot);
            }
        }

        bots.Sort((a, b) => (a.Position - point).sqrMagnitude.CompareTo((b.Position - point).sqrMagnitude));
        for (int i = 0; i < bots.Count; i++)
        {
            if (!Orders.ContainsKey(bots[i]))
            {
                Units.StandByGuard.Hold(bots[i]);
            }
            Escorts.Remove(bots[i]);
            Orders[bots[i]] = new MoveOrder
            {
                Destination = Slot(point, i),
                Run = run,
                Forced = forced,
                LastProgressAt = Time.time
            };
        }

        if (bots.Count > 0)
        {
            Plugin.Log.LogInfo($"Order: {bots.Count} unit(s) {(forced ? "forced move" : run ? "run" : "move")} to {point}");
        }
        return bots.Count;
    }

    public static int Patrol(IList<Player> units, Vector3 point, bool run)
    {
        CheckWorld();
        List<BotOwner> bots = AliveBots(units, null);
        bots.Sort((a, b) => (a.Position - point).sqrMagnitude.CompareTo((b.Position - point).sqrMagnitude));
        for (int i = 0; i < bots.Count; i++)
        {
            Vector3 end = Slot(point, i);
            Vector3[] route = { bots[i].Position, end };
            Begin(bots[i], new MoveOrder
            {
                Destination = end,
                Run = run,
                Route = route,
                RouteIndex = 1,
                Loop = true,
                LastProgressAt = Time.time
            });
        }

        if (bots.Count > 0)
        {
            Plugin.Log.LogInfo($"Order: {bots.Count} unit(s) patrol between their positions and {point}");
        }
        return bots.Count;
    }

    public const float DefendMinRadius = 3f;
    public const float DefendMaxRadius = 60f;
    public const float DefendDefaultRadius = 10f;
    private const float DefendPostRing = 0.5f;

    // Posts on a ring at half the radius, so a group covers the circle facing outward; one bot holds the centre.
    public static int Defend(IList<Player> units, Vector3 center, float radius)
    {
        CheckWorld();
        radius = Mathf.Clamp(radius, DefendMinRadius, DefendMaxRadius);
        List<BotOwner> bots = AliveBots(units, null);
        bots.Sort((a, b) => (a.Position - center).sqrMagnitude.CompareTo((b.Position - center).sqrMagnitude));
        for (int i = 0; i < bots.Count; i++)
        {
            Vector3 post = center;
            if (bots.Count > 1)
            {
                float angle = i * Mathf.PI * 2f / bots.Count;
                Vector3 candidate = center + new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * (radius * DefendPostRing);
                post = NavSnap.Snap(candidate, center, SnapRadius);
            }
            Begin(bots[i], new MoveOrder
            {
                Destination = post,
                Defend = true,
                Center = center,
                Radius = radius,
                LastProgressAt = Time.time
            });
        }

        if (bots.Count > 0)
        {
            Plugin.Log.LogInfo($"Order: {bots.Count} unit(s) defend {radius:F0} m around {center}");
        }
        return bots.Count;
    }

    public static int Follow(IList<Player> units, Player target, bool run)
    {
        CheckWorld();
        if (!IsAlive(target))
        {
            return 0;
        }

        List<BotOwner> bots = AliveBots(units, target);
        Vector3 targetPosition = target.Position;
        bots.Sort((a, b) => (a.Position - targetPosition).sqrMagnitude.CompareTo((b.Position - targetPosition).sqrMagnitude));
        for (int i = 0; i < bots.Count; i++)
        {
            Begin(bots[i], new MoveOrder
            {
                Destination = bots[i].Position,
                Run = run,
                Follow = target,
                FollowIndex = i + 1,
                LastProgressAt = Time.time
            });
        }

        if (bots.Count > 0)
        {
            Plugin.Log.LogInfo($"Order: {bots.Count} unit(s) follow {target.Profile?.Nickname}");
        }
        return bots.Count;
    }

    public static int SetStance(IList<Player> units, OrderStance stance)
    {
        CheckWorld();
        int count = 0;
        foreach (Player unit in units)
        {
            BotOwner bot = unit != null ? unit.AIData?.BotOwner : null;
            if (bot == null || !IsAlive(unit))
            {
                continue;
            }

            if (stance == OrderStance.Stand)
            {
                Stances.Remove(bot);
            }
            else
            {
                Stances[bot] = stance;
            }

            if (!Orders.ContainsKey(bot))
            {
                ApplyStance(bot, stance);
            }
            count++;
        }

        if (count > 0)
        {
            Plugin.Log.LogInfo($"Order: {count} unit(s) stance {stance}");
        }
        return count;
    }

    public static OrderStance StanceOf(BotOwner bot) => bot != null && Stances.TryGetValue(bot, out OrderStance stance) ? stance : OrderStance.Stand;

    internal static void ApplyStance(BotOwner bot, OrderStance stance)
    {
        try
        {
            switch (stance)
            {
                case OrderStance.Prone:
                    // TryLay refuses without an enemy in sight; setting IsLay is what the artillery reaction does.
                    if (bot.BotLay.CanProne)
                    {
                        bot.BotLay.IsLay = true;
                    }
                    else if (Plugin.Verbose.Value)
                    {
                        Plugin.Log.LogInfo($"Order: {bot.Profile?.Nickname} can't go prone here");
                    }
                    break;
                case OrderStance.Crouch:
                    bot.SetPose(0f);
                    break;
                default:
                    if (bot.BotLay.IsLay)
                    {
                        bot.BotLay.GetUp(true);
                    }
                    break;
            }
        }
        catch (System.Exception ex)
        {
            Plugin.Log.LogWarning($"Order: stance {stance} failed for {bot.Profile?.Nickname}: {ex.Message}");
        }
    }

    private static List<BotOwner> AliveBots(IList<Player> units, Player skip)
    {
        List<BotOwner> bots = new();
        foreach (Player unit in units)
        {
            BotOwner bot = unit != null && unit != skip ? unit.AIData?.BotOwner : null;
            if (bot != null && IsAlive(unit))
            {
                bots.Add(bot);
            }
        }
        return bots;
    }

    private static void Begin(BotOwner bot, MoveOrder order)
    {
        if (!Orders.ContainsKey(bot))
        {
            Units.StandByGuard.Hold(bot);
        }
        Escorts.Remove(bot);
        Orders[bot] = order;
    }

    public static int Halt(IList<Player> units)
    {
        int count = 0;
        foreach (Player unit in units)
        {
            BotOwner bot = unit != null ? unit.AIData?.BotOwner : null;
            if (bot != null)
            {
                Escorts.Remove(bot);
            }
            if (bot != null && Orders.Remove(bot))
            {
                Units.StandByGuard.Release(bot);
                bot.Mover?.Stop();
                count++;
            }
        }
        return count;
    }

    public static void Complete(BotOwner bot)
    {
        if (bot != null && Orders.Remove(bot, out MoveOrder order))
        {
            Escorts[bot] = order;
            Units.StandByGuard.Release(bot);
        }
    }

    public static void Clear()
    {
        foreach (BotOwner bot in Orders.Keys)
        {
            Units.StandByGuard.Release(bot);
        }
        Orders.Clear();
        Escorts.Clear();
        Stances.Clear();
    }

    private static void CheckWorld()
    {
        GameWorld world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
        if (world != _world)
        {
            _world = world;
            Orders.Clear();
            Escorts.Clear();
            Stances.Clear();
            Units.StandByGuard.Clear();
            return;
        }

        Gone.Clear();
        foreach (BotOwner bot in Orders.Keys)
        {
            if (bot == null || bot.IsDead || !IsAlive(bot.GetPlayer))
            {
                Gone.Add(bot);
            }
        }
        foreach (BotOwner bot in Escorts.Keys)
        {
            if (bot == null || bot.IsDead || !IsAlive(bot.GetPlayer))
            {
                Gone.Add(bot);
            }
        }
        foreach (BotOwner bot in Stances.Keys)
        {
            if (bot == null || bot.IsDead || !IsAlive(bot.GetPlayer))
            {
                Gone.Add(bot);
            }
        }
        foreach (BotOwner bot in Gone)
        {
            Orders.Remove(bot);
            Escorts.Remove(bot);
            Stances.Remove(bot);
            Units.StandByGuard.Release(bot);
        }
    }

    internal static bool IsAlive(Player player) => player != null && player.HealthController != null && player.HealthController.IsAlive;

    internal static Vector3 Slot(Vector3 center, int index)
    {
        if (index == 0)
        {
            return center;
        }

        Vector3 candidate = center + Formation.Offset(index, Spacing);
        return NavSnap.Snap(candidate, center, SnapRadius);
    }
}
