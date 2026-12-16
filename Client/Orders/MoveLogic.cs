using DrakiaXYZ.BigBrain.Brains;
using EFT;
using Perun.Client.Units;
using UnityEngine;
using UnityEngine.AI;

namespace Perun.Client.Orders;

public class PerunMoveLogic : CustomLogic
{
    private const float ArriveDistance = 1.2f;
    private const float RepathSeconds = 2f;
    private const float StuckSeconds = 8f;
    private const float SnapRadius = 2f;
    private const int MaxRepaths = 6;

    private const float FollowSpacing = 1.6f;
    private const float FollowHold = 2.5f;
    private const float FollowRepathMoved = 2f;
    private const float FollowRunDistance = 12f;
    private const float EyeHeight = 1.4f;
    private const float HeadingStep = 1.5f;
    private const float GuardLookDistance = 10f;

    private readonly SainGate _sain = new();
    private float _nextPathAt;
    private bool _holding;
    private Vector3 _lastGoal;
    private Vector3 _heading;
    private Vector3 _headingFrom;

    public PerunMoveLogic(BotOwner botOwner) : base(botOwner)
    {
    }

    public override void Start()
    {
        _nextPathAt = 0f;
        _holding = false;
        _sain.Start(BotOwner);
        _heading = Vector3.zero;
    }

    public override void Stop()
    {
        BotOwner.Mover?.Sprint(false);
    }

    public override void Update(CustomLayer.ActionData data)
    {
        if (!OrderService.TryGet(BotOwner, out MoveOrder order))
        {
            return;
        }

        if (_sain.Settling())
        {
            _nextPathAt = 0f;
            return;
        }

        OrderStance stance = OrderService.StanceOf(BotOwner);
        if (order.Follow != null)
        {
            UpdateFollow(order, stance);
            return;
        }
        if (order.Defend)
        {
            UpdateDefend(order, stance);
            return;
        }

        Vector3 position = BotOwner.Position;
        Vector3 flat = order.Destination - position;
        float distance = new Vector2(flat.x, flat.z).magnitude;
        if (distance < ArriveDistance && Mathf.Abs(flat.y) < 2f)
        {
            if (order.Route != null)
            {
                NextLeg(order);
                return;
            }

            OrderService.Complete(BotOwner);
            BotOwner.Mover.Sprint(false);
            BotOwner.Mover.Stop();
            if (stance == OrderStance.Prone)
            {
                OrderService.ApplyStance(BotOwner, stance);
            }
            return;
        }

        float now = Time.time;
        if (distance < order.BestDistance - 0.5f)
        {
            order.BestDistance = distance;
            order.LastProgressAt = now;
        }
        else if (now - order.LastProgressAt > StuckSeconds)
        {
            order.LastProgressAt = now;
            order.Repaths++;
            _nextPathAt = 0f;
            TraceStuck(order, distance);
        }

        if (order.Repaths > MaxRepaths)
        {
            Plugin.Log.LogWarning($"Order: {BotOwner.Profile.Nickname} can't reach {order.Destination}, giving up");
            OrderService.Complete(BotOwner);
            BotOwner.Mover.Stop();
            return;
        }

        Travel(stance, order.Run || order.Forced);

        if (now >= _nextPathAt)
        {
            _nextPathAt = now + RepathSeconds;
            NavMeshPathStatus status = BotOwner.GoToPoint(order.Destination, true, ArriveDistance * 0.8f, false, false);
            if (status == NavMeshPathStatus.PathInvalid)
            {
                order.Repaths++;
            }
        }
    }

    private void Travel(OrderStance stance, bool run)
    {
        if (BotOwner.BotLay.IsLay)
        {
            BotOwner.BotLay.GetUp(true);
        }
        BotOwner.SetPose(stance == OrderStance.Stand ? 1f : 0f);
        BotOwner.SetTargetMoveSpeed(1f);
        BotOwner.Mover.Sprint(run && stance == OrderStance.Stand);
        BotOwner.Steering.LookToMovingDirection();
    }

    private void NextLeg(MoveOrder order)
    {
        order.RouteIndex++;
        if (order.RouteIndex >= order.Route.Length)
        {
            if (!order.Loop)
            {
                OrderService.Complete(BotOwner);
                BotOwner.Mover.Sprint(false);
                BotOwner.Mover.Stop();
                return;
            }
            order.RouteIndex = 0;
        }

        order.Destination = order.Route[order.RouteIndex];
        order.BestDistance = float.MaxValue;
        order.LastProgressAt = Time.time;
        order.Repaths = 0;
        order.Escorted.Clear();
        _nextPathAt = 0f;
    }

    private void UpdateFollow(MoveOrder order, OrderStance stance)
    {
        Player target = order.Follow;
        if (!OrderService.IsAlive(target))
        {
            OrderService.Complete(BotOwner);
            BotOwner.Mover.Sprint(false);
            BotOwner.Mover.Stop();
            return;
        }

        // The wedge turns with where the target walks, not where it looks: a player glancing around would shuffle it.
        Vector3 walked = target.Position - _headingFrom;
        walked.y = 0f;
        if (_heading == Vector3.zero)
        {
            Vector3 look = target.LookDirection;
            look.y = 0f;
            _heading = look.sqrMagnitude > 0.01f ? look.normalized : Vector3.forward;
            _headingFrom = target.Position;
        }
        else if (walked.sqrMagnitude > HeadingStep * HeadingStep)
        {
            _heading = walked.normalized;
            _headingFrom = target.Position;
        }

        Vector3 slot = target.Position + Formation.Wedge(order.FollowIndex, FollowSpacing, _heading) - _heading * FollowHold;
        order.Destination = slot;

        Vector3 flat = slot - BotOwner.Position;
        float distance = new Vector2(flat.x, flat.z).magnitude;
        float now = Time.time;
        Vector3 moved = slot - _lastGoal;

        if (_holding)
        {
            if (moved.sqrMagnitude <= FollowRepathMoved * FollowRepathMoved)
            {
                BotOwner.Steering.LookToPoint(target.Position + Vector3.up * EyeHeight);
                return;
            }
            _holding = false;
            _nextPathAt = 0f;
        }
        else if (distance < ArriveDistance && Mathf.Abs(flat.y) < 2f)
        {
            _holding = true;
            _lastGoal = slot;
            BotOwner.Mover.Sprint(false);
            BotOwner.Mover.Stop();
            if (stance == OrderStance.Prone)
            {
                OrderService.ApplyStance(BotOwner, stance);
            }
            return;
        }

        Travel(stance, order.Run || order.Forced || distance > FollowRunDistance);

        if (now >= _nextPathAt || moved.sqrMagnitude > FollowRepathMoved * FollowRepathMoved)
        {
            _nextPathAt = now + RepathSeconds;
            _lastGoal = slot;
            GoToSlot(slot);
        }
    }

    private void UpdateDefend(MoveOrder order, OrderStance stance)
    {
        Vector3 flat = order.Destination - BotOwner.Position;
        float distance = new Vector2(flat.x, flat.z).magnitude;
        if (distance < ArriveDistance && Mathf.Abs(flat.y) < 2f)
        {
            if (!_holding)
            {
                _holding = true;
                BotOwner.Mover.Sprint(false);
                BotOwner.Mover.Stop();
                if (stance == OrderStance.Prone)
                {
                    OrderService.ApplyStance(BotOwner, stance);
                }
            }
            if (stance == OrderStance.Crouch)
            {
                BotOwner.SetPose(0f);
            }

            Vector3 outward = order.Destination - order.Center;
            outward.y = 0f;
            if (outward.sqrMagnitude > 0.25f)
            {
                BotOwner.Steering.LookToPoint(order.Destination + outward.normalized * GuardLookDistance + Vector3.up * EyeHeight);
            }
            return;
        }

        if (_holding)
        {
            _holding = false;
            _nextPathAt = 0f;
        }
        Travel(stance, order.Run || order.Returning);
        float now = Time.time;
        if (now >= _nextPathAt)
        {
            _nextPathAt = now + RepathSeconds;
            GoToSlot(order.Destination);
        }
    }

    private void GoToSlot(Vector3 slot)
    {
        Vector3 goal = Units.NavSnap.Snap(slot, slot, SnapRadius);
        BotOwner.GoToPoint(goal, true, ArriveDistance * 0.8f, false, false);
    }

    // Verbose only: what holds a bot in place while its order runs (combat pauses, a blocked mover, no path).
    private void TraceStuck(MoveOrder order, float distance)
    {
        if (!Plugin.Verbose.Value)
        {
            return;
        }
        BotMover mover = BotOwner.Mover;
        Plugin.Log.LogInfo(
            $"Order trace [{BotOwner.Profile.Nickname}]: {(order.Forced ? "forced" : order.Run ? "run" : "move")} {distance:F1} m left, try {order.Repaths}; " +
            $"layer {BrainManager.GetActiveLayerName(BotOwner)} / {BrainManager.GetActiveLogic(BotOwner)?.GetType().Name}; " +
            $"enemy {(BotOwner.Memory.GoalEnemy?.Person?.Profile?.Nickname ?? "none")}; " +
            $"mover moving {mover.IsMoving}, path {mover.HasPathAndNoComplete}, pause {mover.Pause} ({mover.RemainPause:F1} s), blocked {mover.Blocked}, speed {mover.DestMoveSpeed:F2}, sprint {mover.Sprinting}; " +
            $"pose {BotOwner.GetPlayer.MovementContext.PoseLevel:F2}, standby {BotOwner.StandBy?.StandByType}, leader {BotOwner.Boss?.IamBoss == true}, follows {BotOwner.BotFollower?.BossToFollow != null}");
    }
}
