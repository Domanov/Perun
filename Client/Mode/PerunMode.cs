using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.CameraControl;
using EFT.UI;
using Perun.Client.Arsenal;
using Perun.Client.View;
using Perun.Client.Compat;
using Perun.Client.UI;
using Perun.Client.Orders;
using Perun.Client.Units;
using UnityEngine;
using static Perun.Client.Mode.Constants.PerunMode;

namespace Perun.Client.Mode;

internal sealed class PerunMode
{
    private const float GraceSeconds = 1.5f;
    private const float FinalApproach = 0.12f;
    private const float DotRadius = 14f;
    private const float KillSelfConfirmSeconds = 3f;
    // The camera waits for the arms just behind the bot's head and ends the zoom a hand's width in front of its face,
    // so it never sits inside the head or helmet model, which would show their insides.
    private const float FaceOffset = 0.15f;
    private const float ZoomOut = 1.5f;
    // A bot woken from standby has its hands animator running again only from the next frames; taking it over at once
    // left its weapon swap stuck halfway.
    private const float WakeDelay = 1f;
    // The game turns its occlusion culling back on (as the controlled body moves, and from the RTS camera, whose
    // baked occlusion data is for street level), so it is switched off every frame; the round-robin pass that shows
    // culled zones again runs every 0.1 s.
    private const float CullingRefreshInterval = 0.1f;
    private const int CullingRefreshBudget = 64;

    public static bool OwnsCamera { get; private set; }

    public bool Active { get; private set; }
    public RtsCamera Camera { get; } = new();

    public Vector3 ReturnPoint => _parking.SavedPosition;

    public bool IsParked(Player player) => player != null && ReferenceEquals(_parking.Body, player);
    public CursorPicker Picker { get; } = new();
    public bool Controlling => Active && _takeover.Active;
    public Player ControlledBot => _takeover.Bot;
    public string Message { get; private set; }
    public float MessageUntil { get; private set; }

    private readonly BodyParking _parking = new();
    private readonly SmoothieSettings _smoothie = new();
    private readonly GameCulling _culling = new();
    private readonly Takeover _takeover = new();

    private Player _player;
    private GamePlayerOwner _owner;
    private Transform _cameraParent;
    private UnityEngine.Camera _camera;
    private float _graceUntil = -1f;
    private bool _nightVisionWasOn;
    private bool _thermalWasOn;
    private bool _exitRequested;
    private bool _claimPending;
    private bool _controlRequested;
    private float _cullingRefreshAt;
    private float _friendlyCheckAt;
    private Task _handsLoad;
    private Player _handsFor;
    private Player _handsPrefetched;
    private float _claimUntil;
    private bool _teleportArmed;
    private bool _returnArmed;
    private bool _patrolArmed;
    private bool _followArmed;
    private bool _moveArmed;
    private bool _grenadeArmed;
    private bool _defendArmed;
    private Player _settling;
    private readonly CameraFlight _flight = new();
    private bool _flyingBack;
    private Player _finishWhenArrived;
    private bool _finalApproach;
    private float _settleUntil;
    private float _settleFrom;
    private readonly (KeyCode key, bool needsCtrl, Action<bool> action)[] _hotkeys;

    public Player Player => _player;

    public UnityEngine.Camera ViewCamera => _camera;

    public PerunMode()
    {
        _hotkeys = new (KeyCode, bool, Action<bool>)[]
        {
            (KeyCode.F, true, _ => FocusSelected()),
            (KeyCode.T, false, _ => Hud?.ToggleTab(AssetTab.Environment)),
            (KeyCode.N, false, _ => RtsVision.Cycle()),
            (KeyCode.B, false, _ => Hud?.ToggleTab(AssetTab.Units)),
            (KeyCode.I, false, _ => Hud?.ToggleTab(AssetTab.Arsenal)),
            (KeyCode.P, false, _ => TogglePause()),
            (KeyCode.Delete, false, RemoveSelection),
            (KeyCode.X, false, _ => HaltSelection()),
            (KeyCode.H, false, _ => ToggleHud()),
            (KeyCode.F1, false, _ => ToggleHelp()),
            (KeyCode.L, false, _ => ToggleLock()),
            (KeyCode.Home, false, _ => BackToBody()),
            (KeyCode.Alpha1, false, _ => Hud?.TogglePanel(HudPanel.List)),
            (KeyCode.Alpha2, false, _ => Hud?.TogglePanel(HudPanel.Command)),
            (KeyCode.Alpha3, false, _ => Hud?.TogglePanel(HudPanel.Dock)),
            (KeyCode.Alpha4, false, _ => Hud?.TogglePanel(HudPanel.Status))
        };

        Picker.PlaceHandler = PlaceUnits;
        Camera.WheelHandler = SpreadGroup;
        Picker.CancelHandler = CancelPlacing;
        Picker.IsPlacing = IsPlacing;
        Picker.ScreenClickHandler = ClickOnScreen;
        Picker.OrderHandler = IssueOrder;
        Picker.CanCircle = () => Commands.CanUseOrders && !SelectionWatchOnly;
        Picker.DefendArmed = () => _defendArmed;
        Picker.DefendHandler = DefendAt;
        Picker.IsLinking = () => Hud?.Spawn.Linking == true;
        Picker.LinkHandler = LinkUnits;
        Picker.UnlinkHandler = UnlinkUnit;
    }

    private void UnlinkUnit(Player unit)
    {
        BotOwner member = unit.AIData?.BotOwner;
        if (member == null || Bots.IsProtected(unit))
        {
            return;
        }
        string error = GroupLeadership.Separate(member);
        Notify(error == null ? string.Format(LabelLeavesGroup, unit.Profile?.Nickname) : string.Format(LabelStays, unit.Profile?.Nickname, error));
    }

    private void LinkUnits(Player from, Player to)
    {
        BotOwner member = from.AIData?.BotOwner;
        BotOwner target = to.AIData?.BotOwner;
        if (member == null || target == null || Bots.IsProtected(from) || Bots.IsProtected(to))
        {
            Notify(LabelOnlyBotsLinked);
            return;
        }
        string error = GroupLeadership.Join(member, target, out BotOwner leader);
        if (error != null)
        {
            Notify(string.Format(LabelCantLink, error));
            return;
        }
        Notify(string.Format(LabelFollows, from.Profile?.Nickname, leader.Profile?.Nickname));
    }

    private void ToggleHud()
    {
        if (Hud != null)
        {
            Hud.Hidden = !Hud.Hidden;
            if (Hud.Hidden)
            {
                Notify(LabelInterfaceHidden);
            }
        }
    }

    private void ToggleHelp()
    {
        if (Hud != null)
        {
            Hud.HelpVisible = !Hud.HelpVisible;
        }
    }

    private bool IsPlacing() => _teleportArmed || _returnArmed || _patrolArmed || _followArmed || _moveArmed || _grenadeArmed || (Hud != null && (Hud.Spawn.Armed || Hud.Events.Armed));

    public float GroupSpacing { get; private set; } = SpawnService.DefaultGroupSpacing;

    private bool SpreadGroup(float wheel)
    {
        if ((Hud?.Spawn.Group == null && !_teleportArmed) || !(Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)))
        {
            return false;
        }
        GroupSpacing = Mathf.Clamp(Mathf.Round((GroupSpacing + wheel * 0.1f) * 10f) / 10f, SpawnService.MinGroupSpacing, SpawnService.MaxGroupSpacing);
        return true;
    }

    public bool ReturnArmed => _returnArmed;

    public bool WatchingDead => Active && _dead;

    private bool _dead;
    private float _killSelfUntil;
    private bool _killSelfRequested;

    // The dot stands for your parked character: clicking it selects you and arms moving where you return.
    private bool ClickOnScreen(Vector2 cursor)
    {
        if (_dead || _returnArmed || _camera == null || !CursorPicker.ToScreen(_camera, ReturnPoint, out Vector2 dot) || (dot - cursor).sqrMagnitude > DotRadius * DotRadius)
        {
            return false;
        }
        if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
        {
            Picker.Toggle(_player);
        }
        else
        {
            Picker.SelectOnly(_player);
        }
        _teleportArmed = false;
        Hud?.Spawn.Disarm();
        _returnArmed = true;
        Notify(LabelPickReturn);
        return true;
    }

    public bool TeleportArmed => _teleportArmed;

    public void ArmTeleport()
    {
        if (Picker.Selection.Count == 0)
        {
            Notify(LabelSelectUnitsFirst);
            return;
        }
        if (OnlyWatchable())
        {
            return;
        }
        _returnArmed = false;
        _patrolArmed = false;
        _followArmed = false;
        _moveArmed = false;
        _grenadeArmed = false;
        _defendArmed = false;
        Hud?.Events.Disarm();
        _teleportArmed = true;
        Notify(LabelPickTeleport);
    }

    public bool PatrolArmed => _patrolArmed;

    public bool FollowArmed => _followArmed;

    public OrderStance LastStance { get; private set; } = OrderStance.Stand;

    public bool MoveArmed => _moveArmed;

    // The map click that follows does what a right-click does (Shift runs, Ctrl forces), for players without the habit.
    public void ArmMove()
    {
        if (Picker.Selection.Count == 0)
        {
            Notify(LabelSelectUnitsFirst);
            return;
        }
        if (OnlyWatchable())
        {
            return;
        }
        _returnArmed = false;
        _teleportArmed = false;
        _patrolArmed = false;
        _followArmed = false;
        _grenadeArmed = false;
        _defendArmed = false;
        Hud?.Spawn.Disarm();
        Hud?.Events.Disarm();
        _moveArmed = true;
        Notify(LabelPickMove);
    }

    // Stance of the first selected bot (what the stance switch shows), or the last stance ordered.
    public OrderStance SelectionStance()
    {
        for (int i = 0; i < Picker.Selection.Count; i++)
        {
            BotOwner bot = Picker.Selection[i].AIData?.BotOwner;
            if (bot != null)
            {
                return OrderService.StanceOf(bot);
            }
        }
        return LastStance;
    }

    public bool GrenadeArmed => _grenadeArmed;

    public bool DefendArmed => _defendArmed;

    // The Defend tile arms a right-click: a plain one defends the default circle, a drag sizes it.
    public void ArmDefend()
    {
        if (ArmOrder())
        {
            Hud?.Events.Disarm();
            _defendArmed = true;
            Notify(LabelPickDefend);
        }
    }

    public void DisarmDefend() => _defendArmed = false;

    private void DefendAt(Vector3 center, float radius)
    {
        _defendArmed = false;
        if (OnlyWatchable())
        {
            return;
        }
        int defending = Commands.Defend(Picker.Selection, center, radius);
        Notify(defending == 0 ? LabelSelectBotsFirst : string.Format(LabelDefending, defending, Mathf.RoundToInt(Mathf.Clamp(radius, OrderService.DefendMinRadius, OrderService.DefendMaxRadius))));
    }

    public void ArmGrenade()
    {
        if (ArmOrder())
        {
            Hud?.Events.Disarm();
            _grenadeArmed = true;
            Notify(LabelPickGrenade);
        }
    }

    public void HealOrderSelection()
    {
        if (!Commands.CanUseOrders)
        {
            Notify(LabelOrdersHostOnly);
            return;
        }
        if (Picker.Selection.Count == 0 || OnlyWatchable())
        {
            return;
        }

        int healing = Commands.HealOrder(Picker.Selection);
        Notify(healing == 0 ? LabelNoMeds : string.Format(LabelHealing, healing));
    }

    public void ArmPatrol()
    {
        if (ArmOrder())
        {
            _patrolArmed = true;
            Notify(LabelPickPatrol);
        }
    }

    public void ArmFollow()
    {
        if (ArmOrder())
        {
            _followArmed = true;
            Notify(LabelPickFollow);
        }
    }

    private bool ArmOrder()
    {
        if (!Commands.CanUseOrders)
        {
            Notify(LabelOrdersHostOnly);
            return false;
        }
        if (Picker.Selection.Count == 0)
        {
            Notify(LabelSelectUnitsFirst);
            return false;
        }
        if (OnlyWatchable())
        {
            return false;
        }
        _returnArmed = false;
        _teleportArmed = false;
        _patrolArmed = false;
        _followArmed = false;
        _moveArmed = false;
        _grenadeArmed = false;
        _defendArmed = false;
        Hud?.Spawn.Disarm();
        return true;
    }

    public void SetStance(OrderStance stance)
    {
        if (!Commands.CanUseOrders)
        {
            Notify(LabelOrdersHostOnly);
            return;
        }
        if (Picker.Selection.Count == 0)
        {
            Notify(LabelSelectUnitsFirst);
            return;
        }
        if (OnlyWatchable())
        {
            return;
        }
        Commands.SetStance(Picker.Selection, stance);
        LastStance = stance;
        Notify(string.Format(LabelStanceSet, stance));
    }

    private void TeleportSelection(Vector3 point, float? yaw = null)
    {
        if (float.IsInfinity(point.x))
        {
            Notify(LabelCantTeleport);
            return;
        }
        bool self = Picker.IsSelected(_player);
        if (self)
        {
            _parking.MoveReturn(point);
        }
        int count = Commands.Teleport(WithoutSelf(), point, yaw, GroupSpacing);
        Notify(count == 0 && self ? LabelReturnHere : count == 0 ? LabelNothingToTeleport : string.Format(LabelTeleported, count, Skipped));
    }

    public PerunHud Hud { get; set; }

    public void Tick()
    {
        _takeover.Tick();
        if (_graceUntil > 0f && Time.time >= _graceUntil)
        {
            _graceUntil = -1f;
            if (!Active)
            {
                GodMode.Disable();
                AiIgnore.Disable();
                Log("protection off");
            }
        }

        if (Active && !IsValid(_player))
        {
            Abort("raid or character gone");
            return;
        }

        if (_takeover.Active && Input.GetKeyDown(Plugin.ToggleKey.Value.MainKey) && !PerunHud.InputBlocked)
        {
            StopControl(null);
            return;
        }

        if (Plugin.ToggleKey.Value.IsDown() && !PerunHud.InputBlocked)
        {
            if (Plugin.Verbose.Value)
            {
                Log($"toggle key: active={Active} controlling={_takeover.Active}");
            }
            if (Controlling)
            {
                StopControl(null);
                return;
            }
            if (Active)
            {
                Exit();
            }
            else
            {
                TryEnter();
            }
        }

        if (!Active)
        {
            return;
        }

        _parking.Hold(_player);

        if (_exitRequested)
        {
            _exitRequested = false;
            Exit();
            return;
        }

        if (_killSelfRequested)
        {
            _killSelfRequested = false;
            KillSelf();
            return;
        }

        RefreshCulling();

        if (_takeover.Active)
        {
            TickControl();
            return;
        }

        if (_settling != null)
        {
            TickSettle();
            return;
        }

        if (_finishWhenArrived != null)
        {
            TickArrival();
            return;
        }

        if (_handsLoad != null && _handsLoad.IsCompleted)
        {
            if (_handsLoad.IsFaulted)
            {
                Plugin.Log.LogWarning($"Control: loading the bot's arms failed: {_handsLoad.Exception?.GetBaseException().Message}");
            }
            _handsLoad = null;
            Player waiting = _handsFor;
            _handsFor = null;
            if (waiting != null && Picker.Selected == waiting)
            {
                TakeControl(false);
            }
            else
            {
                FlyBack();
            }
            return;
        }

        if (_controlRequested)
        {
            _controlRequested = false;
            TakeControl();
            return;
        }

        if (_flight.Active)
        {
            return;
        }

        KeepCursor();
        Camera.Tick();
        Picker.Tick(_camera);
        PrefetchHands();

        if (PerunHud.InputBlocked)
        {
            return;
        }

        bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
        foreach ((KeyCode key, bool needsCtrl, Action<bool> action) in _hotkeys)
        {
            if (Input.GetKeyDown(key) && (!needsCtrl || ctrl))
            {
                action(ctrl);
            }
        }

        if (Input.GetKeyDown(Plugin.ControlKey.Value) && _handsLoad == null && _settling == null)
        {
            TakeControl();
        }
    }

    private static bool FikaAllowsControl => !FikaInfo.Present || (Plugin.FikaControl.Value && FikaInfo.IsServer && !FikaInfo.IsHeadless);

    public void RequestControl() => _controlRequested = Active && !_takeover.Active && _handsLoad == null && _settling == null && !_flight.Active;

    private void PrefetchHands()
    {
        Player selected = Picker.Selection.Count == 1 ? Picker.Selected : null;
        if (selected == _handsPrefetched)
        {
            return;
        }
        _handsPrefetched = selected;
        if (selected != null && CanControlSelection)
        {
            ControlHands.Prefetch(selected);
        }
    }

    public bool CanControlSelection =>
        !Commands.IsRemote && FikaAllowsControl && Picker.Selection.Count == 1 && Picker.Selected?.AIData?.BotOwner != null && !Bots.IsProtected(Picker.Selected);

    private void TakeControl(bool loadArms = true)
    {
        if (Reflect.Lacks(Feature.Control))
        {
            Notify(LabelControlUnsupported);
            return;
        }
        if (Commands.IsRemote || !FikaAllowsControl)
        {
            Notify(FikaInfo.Present ? LabelFikaControlHostOnly : LabelControlUnavailable);
            return;
        }

        if (OnlyWatchable())
        {
            return;
        }

        if (!CanControlSelection)
        {
            Notify(LabelSelectOneBot);
            return;
        }

        Player bot = Picker.Selected;
        if (OrbitCompat.IsAsleep(bot))
        {
            FlyTo(bot);
            Notify(string.Format(LabelOrbitAsleep, bot.Profile?.Nickname));
            return;
        }
        if (!_flight.Active || _flyingBack)
        {
            _flyingBack = false;
            _flight.Start(_camera.transform, () => ShoulderPose(bot), Time.unscaledTime);
        }
        if (loadArms)
        {
            Task load = null;
            try
            {
                load = ControlHands.Prepare(bot);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Control: couldn't start loading the bot's arms: {ex.Message}");
            }
            if (load != null)
            {
                _handsLoad = load;
                _handsFor = bot;
                Notify(string.Format(LabelLoadingArms, bot.Profile?.Nickname));
                return;
            }
        }

        if (!Possession.Begin(bot))
        {
            FlyBack();
            Notify(LabelCantControl);
            return;
        }

        if (Possession.JustWoke || !Settled(bot))
        {
            _settling = bot;
            _settleFrom = Time.time + (Possession.JustWoke ? WakeDelay : 0f);
            _settleUntil = _settleFrom + 3f;
            Plugin.Log.LogInfo($"Control: waiting for {bot.Profile?.Nickname} to stand still with free hands");
            return;
        }

        FinishWhenArrived(bot);
    }

    private static Pose EyePose(Player bot)
    {
        if (bot == null || bot.PlayerBones == null)
        {
            return new Pose(Vector3.zero, Quaternion.identity);
        }
        Vector3 look = bot.LookDirection.sqrMagnitude > 0.01f ? bot.LookDirection.normalized : bot.Transform.forward;
        return new Pose(bot.PlayerBones.Head.position + look * FaceOffset, Quaternion.LookRotation(look));
    }


    private static Pose ShoulderPose(Player bot)
    {
        Pose eye = EyePose(bot);
        return new Pose(eye.position - eye.rotation * Vector3.forward * 0.95f + Vector3.up * 0.15f, eye.rotation);
    }

    private void FinishWhenArrived(Player bot)
    {
        _finishWhenArrived = bot;
        _finalApproach = false;
    }

    private void TickArrival()
    {
        Player bot = _finishWhenArrived;
        if (bot == null || bot.HealthController == null || !bot.HealthController.IsAlive)
        {
            _finishWhenArrived = null;
            _finalApproach = false;
            Possession.End();
            FlyBack();
            return;
        }
        bot.Move(Vector2.zero);
        if (!_flight.Arrived)
        {
            return;
        }
        if (!_finalApproach)
        {
            _finalApproach = true;
            _flight.Start(_camera.transform, () => EyePose(bot), Time.unscaledTime, FinalApproach);
            return;
        }
        _finishWhenArrived = null;
        _finalApproach = false;
        FinishTakeControl(bot);
    }

    private void FlyBack()
    {
        if (_flight.Active && _camera != null)
        {
            _flyingBack = true;
            _flight.Start(_camera.transform, Camera.CurrentPose, Time.unscaledTime);
        }
    }


    private static bool Settled(Player bot)
    {
        EPlayerState state = bot.CurrentManagedState?.Name ?? EPlayerState.None;
        return !bot.IsSprintEnabled && (state == EPlayerState.Idle || state == EPlayerState.ProneIdle) && HandsFree(bot);
    }

    private static bool HandsFree(Player bot)
    {
        switch (bot.HandsController)
        {
            case null:
                return false;
            case Player.FirearmController firearm:
                return firearm.CanRemove() && !firearm.IsInReloadOperation() && !firearm.Blindfire;
            case Player.EmptyHandsController:
            case Player.KnifeController:
                return bot.HandsController.CanRemove();
            default:
                return false;
        }
    }

    private void TickSettle()
    {
        Player bot = _settling;
        if (bot == null || bot.HealthController == null || !bot.HealthController.IsAlive)
        {
            _settling = null;
            Possession.End();
            FlyBack();
            return;
        }

        bot.EnableSprint(false);
        bot.Move(Vector2.zero);
        bool settled = Time.time >= _settleFrom && Settled(bot);
        if (!settled && Time.time < _settleUntil)
        {
            return;
        }

        _settling = null;
        if (!settled)
        {
            Possession.End();
            FlyBack();
            Plugin.Log.LogWarning($"Control: {bot.Profile?.Nickname} didn't settle (state {bot.CurrentManagedState?.Name}, hands {bot.HandsController?.GetType().Name}, free {HandsFree(bot)})");
            Notify(string.Format(LabelBusy, bot.Profile?.Nickname));
            return;
        }
        FinishWhenArrived(bot);
    }

    private void FinishTakeControl(Player bot)
    {
        RtsVision.Off();
        // After death Fika has switched your controls off; they are still the raid's owner object the bot's copy comes from.
        GamePlayerOwner owner = _dead ? _player.GetComponentInChildren<GamePlayerOwner>() : _owner;
        string error = _takeover.Begin(_player, owner, bot);
        if (error != null)
        {
            Possession.End();
            FlyBack();
            Notify(string.Format(LabelCantTakeControl, error));
            return;
        }

        _flight.Stop();
        _flyingBack = false;
        Camera.Follow(null);
        Picker.Reset();
        _cullingRefreshAt = Time.time + 1f;
        ShowCursor(false);
        Notify(string.Format(LabelYouControl, bot.Profile?.Nickname, Plugin.ToggleKey.Value));
        Plugin.Log.LogInfo($"Control: took {bot.Profile?.Nickname}");
    }

    private void OpenCrate(Player bot)
    {
        if (FikaInfo.Present || Commands.IsRemote)
        {
            Notify(LabelCrateSinglePlayer);
            return;
        }
        try
        {
            string error = ArsenalCrate.Open(_takeover.Owner, bot);
            if (error != null)
            {
                Notify(string.Format(LabelCantOpenCrate, error));
            }
            else if (ArsenalCrate.Count == 0)
            {
                Notify(LabelCrateEmpty);
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"Arsenal crate failed to open: {ex}");
            Notify(LabelCrateFailed);
        }
    }


    private void RefreshCulling()
    {
        int zoneBudget = 0;
        if (Time.time >= _cullingRefreshAt)
        {
            _cullingRefreshAt = Time.time + CullingRefreshInterval;
            zoneBudget = CullingRefreshBudget;
        }
        _culling.Reinforce(zoneBudget);
    }

    private void TickControl()
    {
        Player bot = _takeover.Bot;
        if (bot == null || bot.HealthController == null || !bot.HealthController.IsAlive)
        {
            StopControl(LabelControlEndedDied, died: true);
            return;
        }

        if (Time.time >= _friendlyCheckAt && Possession.Bot != null)
        {
            _friendlyCheckAt = Time.time + 0.5f;
            GroupLeadership.KeepFriendly(Possession.Bot);
        }

        if (Input.GetKeyDown(Plugin.CrateKey.Value) && !PerunHud.InputBlocked && !ArsenalCrate.IsOpen)
        {
            OpenCrate(bot);
        }
    }

    private void RebindCamera()
    {
        UnityEngine.Camera current = CameraManager.Exist ? CameraManager.Instance.Camera : null;
        if (current == null)
        {
            return;
        }
        if (current != _camera)
        {
            _cameraParent = current.transform.parent;
            _camera = current;
            Camera.Rebind(current);
            Plugin.Log.LogInfo("Control: the game replaced its camera, RTS view moved to the new one");
        }
        if (current.transform.parent != null)
        {
            current.transform.SetParent(null, true);
        }
    }

    private void StopControl(string reason, bool died = false)
    {
        Player bot = _takeover.Bot;
        IReadOnlyList<string> failed = _takeover.End();
        Possession.End();
        if (!Active)
        {
            return;
        }
        if (_takeover.LastEndCritical)
        {
            Plugin.Log.LogError($"Control: giving {bot?.Profile?.Nickname} back left things broken ({string.Join(", ", failed)}); leaving RTS mode to restore your character");
            Exit();
            Notify(string.Format(LabelGiveBackFailed, failed[0]));
            return;
        }
        RebindCamera();
        _culling.Apply();
        ShowCursor(true);
        if (bot != null && _camera != null)
        {
            Pose eyes = EyePose(bot);
            Camera.JumpTo(bot.Position, eyes.rotation.eulerAngles.y);
            if (!died)
            {
                Picker.SelectOnly(bot);
            }
            _flyingBack = true;
            _flight.Start(_camera.transform, eyes, Camera.CurrentPose, Time.unscaledTime, ZoomOut);
            if (Plugin.Verbose.Value)
            {
                Log($"zoom out from {bot.Profile?.Nickname}");
            }
        }
        Notify(failed.Count == 0 ? reason ?? string.Format(LabelBackToAi, bot?.Profile?.Nickname) : string.Format(LabelBackToAiFailed, bot?.Profile?.Nickname, failed.Count));
        Plugin.Log.LogInfo("Control: released");
    }

    public void RequestExit() => _exitRequested = Active;

    public void TogglePause() => Commands.SetPaused(!WorldPause.Paused);

    public void FocusSelected()
    {
        if (Picker.Selected != null)
        {
            FlyTo(Picker.Selected);
        }
    }

    public void FlyTo(Player player)
    {
        if (player == null)
        {
            return;
        }

        Camera.Follow(null);
        Camera.Focus(IsParked(player) ? ReturnPoint : player.Position);
    }

    public void ToggleLock()
    {
        if (Camera.Following != null)
        {
            Camera.Follow(null);
        }
        else if (IsParked(Picker.Selected))
        {
            BackToBody();
        }
        else if (Picker.Selected != null)
        {
            Camera.Follow(Picker.Selected);
        }
    }

    public void BackToBody()
    {
        Camera.Follow(null);
        Camera.Focus(_parking.SavedPosition);
    }

    public void HealSelection()
    {
        if (Picker.Selection.Count == 0)
        {
            return;
        }

        if (OnlyWatchable())
        {
            return;
        }

        int healed = Commands.Heal(Picker.Selection);
        Notify(healed == 0 ? LabelNobodyToHeal : string.Format(LabelHealed, healed, Skipped));
    }

    public void HaltSelection()
    {
        if (Picker.Selection.Count == 0)
        {
            return;
        }

        if (OnlyWatchable())
        {
            return;
        }

        int halted = Commands.Halt(Picker.Selection);
        Notify(string.Format(LabelHalted, halted, Skipped));
    }

    public void RemoveSelection(bool kill)
    {
        if (Picker.Selection.Count == 0)
        {
            return;
        }

        if (OnlyWatchable())
        {
            return;
        }

        bool self = Picker.IsSelected(_player);
        if (self && kill && Time.time > _killSelfUntil)
        {
            _killSelfUntil = Time.time + KillSelfConfirmSeconds;
            Notify(LabelConfirmKillSelf);
            return;
        }
        if (self && !kill && Picker.Selection.Count == 1)
        {
            Notify(LabelCantRemoveSelf);
            return;
        }

        Commands.Remove(WithoutSelf(), kill);
        Picker.ClearSelection();
        _killSelfRequested = self && kill;
    }

    private List<Player> WithoutSelf()
    {
        List<Player> units = new(Picker.Selection);
        units.Remove(_player);
        return units;
    }

    // Your character is parked under the map and protected while RTS mode runs, so it leaves RTS mode first. Runs from
    // Tick: the Kill button is drawn by the HUD, which can't have RTS mode torn down mid-frame.
    private void KillSelf()
    {
        Player player = _player;
        _killSelfUntil = 0f;
        Exit();
        _graceUntil = -1f;
        GodMode.Disable();
        AiIgnore.Disable();
        Log("protection off, killing your character");
        player.ActiveHealthController?.Kill(EDamageType.Undefined);
    }

    private bool PlaceUnits(Vector3 point, float? yaw)
    {
        if (_returnArmed)
        {
            _returnArmed = false;
            if (float.IsInfinity(point.x))
            {
                Notify(LabelCantReturnThere);
                return true;
            }
            _parking.MoveReturn(point);
            Notify(LabelReturnHere);
            return true;
        }

        if (_teleportArmed)
        {
            _teleportArmed = false;
            TeleportSelection(point, yaw ?? Camera.Yaw);
            return true;
        }

        if (_moveArmed)
        {
            _moveArmed = false;
            _grenadeArmed = false;
            _defendArmed = false;
            IssueOrder(point, ShiftHeld(), Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl));
            return true;
        }

        if (_grenadeArmed)
        {
            _grenadeArmed = false;
            _defendArmed = false;
            GrenadeResult thrown = Commands.Grenade(Picker.Selection, point);
            Notify(thrown == GrenadeResult.Thrown ? LabelGrenadeThrown : thrown == GrenadeResult.NoGrenade ? LabelNoGrenades : LabelGrenadeOutOfReach);
            return true;
        }

        if (_patrolArmed)
        {
            _patrolArmed = false;
            int patrolling = Commands.Patrol(Picker.Selection, point, ShiftHeld());
            Notify(patrolling == 0 ? LabelSelectBotsFirst : string.Format(LabelPatrolling, patrolling));
            return true;
        }

        if (_followArmed)
        {
            _followArmed = false;
            Player target = Picker.Hovered;
            // Your own character is parked under the map while RTS mode runs.
            if (target == null || target.IsYourPlayer)
            {
                _followArmed = true;
                Notify(LabelClickUnitToFollow);
                return true;
            }
            int following = Commands.Follow(Picker.Selection, target, ShiftHeld());
            Notify(following == 0 ? LabelSelectBotsFirst : string.Format(LabelFollowing, following, target.Profile?.Nickname));
            return true;
        }

        EventsPanel events = Hud?.Events;
        if (events != null && events.Armed)
        {
            events.Disarm();
            Notify(World.MortarStrike.Call(point, events.Settings) ? LabelMortarCalled : LabelMortarFailed);
            return true;
        }

        SpawnPanel spawn = Hud?.Spawn;
        if (spawn == null || !spawn.Armed)
        {
            return false;
        }

        if (spawn.Group != null)
        {
            if (!Commands.SpawnGroup(spawn.Group, spawn.GroupDifficulty, point, yaw ?? Camera.Yaw, GroupSpacing))
            {
                Notify(LabelHostTooOld);
            }
            return true;
        }

        Commands.Spawn(spawn.Role, spawn.Difficulty, spawn.Count, point, yaw ?? Camera.Yaw);
        return true;
    }

    private void IssueOrder(Vector3 point, bool run, bool forced)
    {
        if (OnlyWatchable())
        {
            return;
        }

        if (Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt))
        {
            TeleportSelection(point);
            return;
        }

        if (float.IsInfinity(point.x))
        {
            Notify(LabelCantMoveThere);
            return;
        }

        int count = Commands.Move(Picker.Selection, point, run, forced);
        Notify(count == 0 ? LabelSelectBotsFirst : string.Format(LabelOrdered, count, (forced ? LabelForcedMove : run ? LabelRun : LabelMove), Skipped));
    }

    private static bool ShiftHeld() => Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);

    private bool CancelPlacing()
    {
        if (_patrolArmed || _followArmed || _moveArmed || _grenadeArmed || _defendArmed)
        {
            _patrolArmed = false;
            _followArmed = false;
            _moveArmed = false;
            _grenadeArmed = false;
            _defendArmed = false;
            Notify(LabelOrderCancelled);
            return true;
        }

        if (_returnArmed)
        {
            _returnArmed = false;
            Notify(LabelReturnUnchanged);
            return true;
        }

        if (_teleportArmed)
        {
            _teleportArmed = false;
            Notify(LabelTeleportCancelled);
            return true;
        }

        if (Hud != null && Hud.Events.Armed)
        {
            Hud.Events.Disarm();
            Notify(LabelMortarCancelled);
            return true;
        }

        SpawnPanel spawn = Hud?.Spawn;
        if (spawn == null || !spawn.Armed)
        {
            return false;
        }

        spawn.Disarm();
        return true;
    }

    public void LateTick()
    {
        if (!Active || _takeover.Active)
        {
            return;
        }
        if (_flight.Active && _camera != null)
        {
            _flight.Tick(_camera.transform, Time.unscaledTime);
            if (_flyingBack && _flight.Arrived)
            {
                _flight.Stop();
                _flyingBack = false;
                Log("zoom out finished");
            }
            return;
        }
        Camera.Apply();
    }

    private void TryEnter()
    {
        if (!Singleton<GameWorld>.Instantiated)
        {
            return;
        }

        Player player = Singleton<GameWorld>.Instance.MainPlayer;
        if (!IsValid(player))
        {
            Notify(LabelNoLivingCharacter);
            return;
        }

        if (FikaInfo.Present && FikaInfo.IsHeadless)
        {
            return;
        }

        if (FikaInfo.Present && !FikaInfo.IsServer)
        {
            RequestGameMaster(player);
            return;
        }

        Enter(player);
    }

    private void RequestGameMaster(Player player)
    {
        string password = Plugin.GameMasterPassword.Value;
        IGameMasterLink link = PerunGameMaster.Link;
        if (string.IsNullOrEmpty(password))
        {
            Notify(LabelHostOnly);
            return;
        }

        if (link == null)
        {
            Notify(LabelBridgeMissing);
            return;
        }

        if (!link.CanClaim)
        {
            Notify(LabelHostNotConfirmed);
            return;
        }

        if (_claimPending && Time.time < _claimUntil)
        {
            return;
        }

        _claimPending = true;
        _claimUntil = Time.time + 10f;
        link.Claim(password, player.ProfileId);
        Notify(LabelAskingGameMaster);
    }

    public void OnClaimResult(bool granted, string message)
    {
        IGameMasterLink link = PerunGameMaster.Link;
        if (!_claimPending)
        {
            if (granted)
            {
                link?.Release();
            }
            return;
        }

        _claimPending = false;
        if (!granted)
        {
            Notify(string.IsNullOrEmpty(message) ? LabelHostSaidNo : message);
            return;
        }

        Player player = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.MainPlayer : null;
        if (link == null || !IsValid(player))
        {
            link?.Release();
            return;
        }

        Commands.Remote = new RemoteSession(link);
        if (!Enter(player))
        {
            Commands.Remote = null;
            link.Release();
            return;
        }

        Notify(LabelYouAreGameMaster);
    }

    public void OnRemoteLost(string reason)
    {
        _claimPending = false;
        if (Commands.Remote == null)
        {
            return;
        }

        Commands.Remote = null;
        if (Active)
        {
            Exit();
        }
        Notify(string.Format(LabelGameMasterEnded, reason));
    }

    private bool Enter(Player player)
    {
        UnityEngine.Camera camera = CameraManager.Exist ? CameraManager.Instance.Camera : null;
        if (camera == null)
        {
            Notify(LabelNoGameCamera);
            return false;
        }

        bool dead = !player.HealthController.IsAlive;
        if (dead && PerunNetwork.SuspendDeathCamera?.Invoke() != true)
        {
            Notify(LabelWaitSpectator);
            return false;
        }

        _player = player;
        _camera = camera;
        _dead = dead;

        if (_dead)
        {
            // Fika keeps the raid going after you die and owns your character's state; only its camera is borrowed.
            _parking.Remember(player);
        }
        else
        {
            if (player.HandsController is Player.FirearmController firearm && firearm.IsAiming)
            {
                firearm.SetAim(false);
            }
            SwitchVision(player, false);

            _owner = player.GetComponentInChildren<GamePlayerOwner>();
            if (_owner != null)
            {
                _owner.enabled = false;
            }

            GodMode.Enable(player);
            AiIgnore.Enable(player);
            _parking.Park(player);
        }
        _smoothie.Apply();
        _culling.Apply();

        Transform cameraTransform = camera.transform;
        _cameraParent = cameraTransform.parent;
        Vector3 start = cameraTransform.position;
        cameraTransform.SetParent(null, true);
        Camera.Begin(camera, _parking.SavedPosition, start, player.Rotation.x);
        if (!_dead)
        {
            ControlScreenEffects.Unhook(player);
        }
        if (Plugin.Verbose.Value)
        {
            List<string> effects = new();
            foreach (MonoBehaviour component in camera.GetComponents<MonoBehaviour>())
            {
                if (component != null && component.enabled)
                {
                    effects.Add(component.GetType().Name);
                }
            }
            Log($"camera effects on: {string.Join(", ", effects)}");
        }
        Picker.Reset();

        _graceUntil = -1f;
        OwnsCamera = true;
        Active = true;
        if (Hud != null)
        {
            Hud.Hidden = false;
        }
        ShowCursor(true);
        Log(Commands.IsRemote ? "entered RTS mode as remote game master" : "entered RTS mode");
        return true;
    }

    private void Exit()
    {
        if (_takeover.Active)
        {
            StopControl(null);
        }
        RtsVision.Off();
        _controlRequested = false;
        _teleportArmed = false;
        _patrolArmed = false;
        _followArmed = false;
        _moveArmed = false;
        _grenadeArmed = false;
        _defendArmed = false;
        _returnArmed = false;
        _handsLoad = null;
        _handsFor = null;
        _handsPrefetched = null;
        _flight.Stop();
        _flyingBack = false;
        if (_finishWhenArrived != null)
        {
            _finishWhenArrived = null;
            Possession.End();
        }
        _finalApproach = false;
        if (_settling != null)
        {
            _settling = null;
            Possession.End();
        }

        Vector3? dropAt = Plugin.DropAtCursor.Value && Picker.HasNavPoint ? Picker.NavPoint : null;

        Active = false;
        OwnsCamera = false;

        _parking.Restore(_player, dropAt);

        if (_camera != null)
        {
            _camera.transform.SetParent(_cameraParent, true);
        }

        if (_owner != null)
        {
            _owner.enabled = true;
        }

        _culling.Restore();
        _smoothie.Restore();
        if (_dead)
        {
            PerunNetwork.ResumeDeathCamera?.Invoke();
        }
        else
        {
            ControlScreenEffects.Hook(_player);
            SwitchVision(_player, true);
        }
        ShowCursor(false);
        Picker.Reset();
        Hud?.Spawn.StopLinking();

        _graceUntil = _dead ? -1f : Time.time + GraceSeconds;
        _dead = false;
        _owner = null;
        _camera = null;
        _cameraParent = null;
        ReleaseRemote();
        Plugin.Log.LogInfo("Left RTS mode");
    }

    private static void ReleaseRemote()
    {
        if (Commands.Remote == null)
        {
            return;
        }

        Commands.Remote = null;
        PerunGameMaster.Link?.Release();
    }

    private void Abort(string reason)
    {
        RtsVision.Off();
        Active = false;
        OwnsCamera = false;
        if (_dead)
        {
            PerunNetwork.ResumeDeathCamera?.Invoke();
            _dead = false;
        }
        _parking.Forget();
        GodMode.Disable();
        AiIgnore.Disable(false);
        _smoothie.Restore();
        _culling.Restore();
        Picker.Reset();
        if (_owner != null)
        {
            _owner.enabled = true;
        }
        _owner = null;
        _camera = null;
        _cameraParent = null;
        _player = null;
        _graceUntil = -1f;
        _exitRequested = false;
        _killSelfRequested = false;
        _killSelfUntil = 0f;
        _claimPending = false;
        _controlRequested = false;
        _teleportArmed = false;
        _patrolArmed = false;
        _followArmed = false;
        _moveArmed = false;
        _grenadeArmed = false;
        _defendArmed = false;
        _returnArmed = false;
        _handsLoad = null;
        _handsFor = null;
        _handsPrefetched = null;
        _flight.Stop();
        _flyingBack = false;
        if (_finishWhenArrived != null)
        {
            _finishWhenArrived = null;
            Possession.End();
        }
        _finalApproach = false;
        if (_settling != null)
        {
            _settling = null;
            Possession.End();
        }
        _takeover.End();
        Possession.End();
        ReleaseRemote();
        UnitRegistry.Clear();
        OrderService.Clear();
        ItemOrders.Clear();
        WorldPause.ResetSilently();
        Hud?.Spawn.Disarm();
        Plugin.Log.LogWarning($"RTS mode stopped: {reason}");
    }

    private void SwitchVision(Player player, bool restore)
    {
        if (player == null)
        {
            return;
        }

        try
        {
            var nightVision = player.NightVisionObserver?.Component?.Togglable;
            var thermal = player.ThermalVisionObserver?.Component?.Togglable;

            if (!restore)
            {
                _nightVisionWasOn = nightVision != null && nightVision.On;
                _thermalWasOn = thermal != null && thermal.On;
                if (_nightVisionWasOn)
                {
                    nightVision.ForceToggle(false);
                }
                if (_thermalWasOn)
                {
                    thermal.ForceToggle(false);
                }
                return;
            }

            if (_nightVisionWasOn && nightVision != null)
            {
                nightVision.ForceToggle(true);
            }
            if (_thermalWasOn && thermal != null)
            {
                thermal.ForceToggle(true);
            }
            _nightVisionWasOn = false;
            _thermalWasOn = false;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"Vision toggle failed: {ex.Message}");
        }
    }

    private static void ShowCursor(bool show)
    {
        CursorSwitcher.SetCursorLockMode(show, Screen.fullScreenMode);
        if (show && Plugin.EdgePan.Value)
        {
            Cursor.lockState = CursorLockMode.Confined;
        }
        Cursor.visible = show;
        if (show)
        {
            CursorSwitcher.SetCursor(ECursorType.Idle);
        }
    }

    private static void KeepCursor()
    {
        if (!Cursor.visible || Cursor.lockState == CursorLockMode.Locked)
        {
            ShowCursor(true);
        }
    }

    // Under Fika the raid goes on after you die (the bridge sets the death camera hooks), so Perun can still run.
    private static bool IsValid(Player player)
    {
        return player != null && Singleton<GameWorld>.Instantiated && player.HealthController != null &&
            (player.HealthController.IsAlive || PerunNetwork.SuspendDeathCamera != null);
    }

    public bool SelectionWatchOnly => Picker.Selection.Count > 0 && CountProtected() == Picker.Selection.Count;

    private string Skipped => CountProtected() > 0 ? LabelBtrSkipped : "";

    private int CountProtected()
    {
        int count = 0;
        IReadOnlyList<Player> selection = Picker.Selection;
        for (int i = 0; i < selection.Count; i++)
        {
            if (Bots.IsProtected(selection[i]))
            {
                count++;
            }
        }
        return count;
    }

    private bool OnlyWatchable()
    {
        if (!SelectionWatchOnly)
        {
            return false;
        }
        Notify(LabelBtrWatchOnly);
        return true;
    }

    private void Notify(string text)
    {
        Message = text;
        MessageUntil = Time.time + 3f;
        Plugin.Log.LogInfo(text);
    }

    private static void Log(string text)
    {
        if (Plugin.Verbose.Value)
        {
            Plugin.Log.LogInfo(text);
        }
    }
}
