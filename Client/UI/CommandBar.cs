using System.Collections.Generic;
using System.Text;
using EFT;
using Perun.Client.Mode;
using Perun.Client.Orders;
using Perun.Client.Units;
using Perun.Client.View;
using UnityEngine;
using static Perun.Client.UI.Constants.CommandBar;
using static Perun.Client.UI.Constants.Markup;

namespace Perun.Client.UI;

internal sealed class CommandBar
{
    public const float Height = 118f;

    private const float Pad = 8f;
    private const float InfoWidth = 230f;
    private const float SectionGap = 16f;
    private const float TileHeight = 32f;
    private const float TileSpacing = 4f;
    private const float MinTileWidth = 54f;
    private const float MaxTileWidth = 92f;
    private const float HealthRowHeight = 14f;
    private const float HealthBarHeight = 7f;
    private const float PercentWidth = 38f;
    private const int GameMasterColumns = 4;
    private const int OrderColumns = 5;
    private const int Unknown = 127;

    private enum Tile
    {
        FlyTo,
        LockCam,
        Control,
        Heal,
        Teleport,
        Deselect,
        Remove,
        Kill,
        Move,
        Halt,
        Patrol,
        Follow,
        Stand,
        Crouch,
        Prone,
        Grenade,
        HealOrder,
        Defend
    }

    private static readonly string[] TileNames =
    {
        TileFlyTo, TileLockCam, TileControl, TileHeal,
        TileTeleport, TileDeselect, TileRemove, TileKill,
        TileMove, TileHalt, TilePatrol, TileFollow,
        LabelStand, LabelCrouch, LabelProne,
        TileGrenade, TileHealOrder, TileDefend
    };

    private static readonly string[] TileGlyphs =
    {
        GlyphFlyTo, GlyphLockCam, GlyphControl, GlyphHeal, GlyphTeleport, GlyphDeselect, GlyphRemove, GlyphKill,
        GlyphMove, GlyphHalt, GlyphPatrol, GlyphFollow, GlyphStand, GlyphCrouch, GlyphProne,
        GlyphGrenade, GlyphHealOrder, GlyphDefend
    };

    private static readonly string[] TileKeys =
    {
        KeyFlyTo, KeyLockCam, null, null, KeyTeleport, null, KeyRemove, KeyKill, KeyMove, KeyHalt, null, null, null, null, null, null, null, KeyDefend
    };

    private static readonly string[] StanceNames = { LabelStand, LabelCrouch, LabelProne };

    private readonly string[] _labels = new string[TileNames.Length];
    private readonly StringBuilder _builder = new(256);
    private bool _labelIcons;
    private KeyCode _labelControlKey;
    private string _title = "";
    private string _info = "";
    private int _health = Unknown;
    private string _ordersTitle = TitleOrders;
    private bool _watchOnly;
    private bool _canControl;
    private bool _canOrders;
    private bool _anyMeds;
    private bool _anyGrenade;
    private OrderStance _stance;
    private float _tileWidth;

    public void Refresh(PerunMode mode)
    {
        CursorPicker picker = mode.Picker;
        int count = picker.Selection.Count;
        if (count == 0)
        {
            return;
        }

        RefreshLabels();
        _watchOnly = mode.SelectionWatchOnly;
        _canControl = mode.CanControlSelection;
        _canOrders = Commands.CanUseOrders;
        _stance = mode.SelectionStance();
        RefreshItems(picker.Selection);
        _ordersTitle = !_canOrders ? TitleOrdersHostOnly : _watchOnly ? TitleOrdersProtected : TitleOrders;

        StringBuilder b = _builder.Clear();
        if (count == 1)
        {
            Player unit = picker.Selected;
            b.Append(MarkupColorOpen).Append(BotKinds.Hex(BotKinds.Classify(unit))).Append('>').Append(unit.Profile?.Nickname ?? Constants.PerunHud.LabelUnknown).Append(MarkupColorEnd);
            if (Commands.IsOurs(unit))
            {
                b.Append("  " + MarkupColorOpen + ColorAccent + ">" + GlyphStar + MarkupColorEnd);
            }
            _title = b.ToString();

            _health = PerunHud.HealthPercent(unit);
            b.Clear();
            b.Append(unit.Profile != null && Bots.IsBot(unit) ? SpawnNames.Of(unit.Profile.Info.Settings.Role) : LabelPlayer);
            b.Append('\n');
            if (OrderService.TryGet(unit.AIData?.BotOwner, out MoveOrder defend) && defend.Defend)
            {
                b.Append(MarkupColorOpen + ColorAccent + ">").Append(defend.Returning ? LabelReturningInfo : string.Empty).Append(LabelDefendingInfo).Append(MarkupColorEnd).Append(Mathf.RoundToInt(defend.Radius)).Append(LabelMetersRadius);
            }
            else if (Commands.TryGetOrder(unit, out Vector3 destination, out bool run, out bool forced))
            {
                b.Append(MarkupColorOpen + ColorAccent + ">").Append(forced ? LabelForcedMove : run ? LabelRunning : LabelMoving).Append(MarkupColorEnd).Append(SeparatorDot).Append(Mathf.RoundToInt(Vector3.Distance(unit.Position, destination))).Append(LabelMetersToGo);
            }
            else
            {
                b.Append(LabelNoOrders);
            }
            b.Append(SeparatorDot).Append(StanceNames[(int)_stance]);
            _info = b.ToString();
            return;
        }

        b.Append(count).Append(LabelUnitsSelected);
        _title = b.ToString();
        _health = Unknown;
        b.Clear();
        int ordered = 0;
        int ours = 0;
        IReadOnlyList<Player> selection = picker.Selection;
        for (int i = 0; i < selection.Count; i++)
        {
            Player unit = selection[i];
            if (Commands.HasOrder(unit))
            {
                ordered++;
            }
            if (Commands.IsOurs(unit))
            {
                ours++;
            }
        }
        b.Append(ours).Append(LabelYoursSuffix).Append(ordered).Append(LabelWithOrders);
        _info = b.ToString();
    }

    private void RefreshItems(IReadOnlyList<Player> selection)
    {
        _anyMeds = false;
        _anyGrenade = false;
        for (int i = 0; i < selection.Count && !(_anyMeds && _anyGrenade); i++)
        {
            _anyMeds |= Commands.HasMeds(selection[i]);
            _anyGrenade |= Commands.HasGrenade(selection[i]);
        }
    }

    private void RefreshLabels()
    {
        bool icons = Plugin.TileIcons.Value;
        KeyCode controlKey = Plugin.ControlKey.Value;
        if (_labels[0] != null && icons == _labelIcons && controlKey == _labelControlKey)
        {
            return;
        }

        _labelIcons = icons;
        _labelControlKey = controlKey;
        StringBuilder b = _builder.Clear();
        for (int i = 0; i < _labels.Length; i++)
        {
            b.Clear();
            if (icons)
            {
                b.Append(TileGlyphs[i]).Append(' ');
            }
            b.Append(TileNames[i]);
            string key = i == (int)Tile.Control ? controlKey.ToString() : TileKeys[i];
            if (key != null)
            {
                b.Append(MarkupTileKeyOpen).Append(key).Append(MarkupTileKeyEnd);
            }
            _labels[i] = b.ToString();
        }
    }

    public void Draw(Rect rect, PerunMode mode)
    {
        GUI.Box(rect, GUIContent.none, Theme.Panel);

        float inner = rect.width - Pad * 2f;
        float tiles = inner - InfoWidth - SectionGap * 2f - TileSpacing * (GameMasterColumns + OrderColumns - 2);
        _tileWidth = Mathf.Clamp(tiles / (GameMasterColumns + OrderColumns), MinTileWidth, MaxTileWidth);
        float height = rect.height - Pad * 2f;

        Rect info = new(rect.x + Pad, rect.y + Pad, InfoWidth, height);
        Rect gameMaster = new(info.xMax + SectionGap, info.y, GridWidth(GameMasterColumns), height);
        Rect orders = new(gameMaster.xMax + SectionGap, info.y, GridWidth(OrderColumns), height);

        if (Event.current.type == EventType.Repaint)
        {
            Theme.Rect(new Rect(info.xMax + SectionGap * 0.5f, info.y, 1f, height), Theme.Hairline);
            Theme.Rect(new Rect(gameMaster.xMax + SectionGap * 0.5f, info.y, 1f, height), Theme.Hairline);
        }

        DrawInfo(info);
        DrawGameMaster(gameMaster, mode);
        DrawOrders(orders, mode);
    }

    private void DrawInfo(Rect rect)
    {
        GUILayout.BeginArea(rect);
        GUILayout.Label(_title, Theme.Header);
        Rect row = GUILayoutUtility.GetRect(0f, HealthRowHeight, Theme.ExpandWidthOptions);
        if (_health <= 100)
        {
            Theme.HealthBar(new Rect(row.x + 2f, row.y + (HealthRowHeight - HealthBarHeight) * 0.5f, row.width - PercentWidth - 2f, HealthBarHeight), _health);
            GUI.Label(new Rect(row.xMax - PercentWidth, row.y, PercentWidth, row.height), Theme.Percent(_health), Theme.Small);
        }
        GUILayout.Label(_info, Theme.Small);
        GUILayout.EndArea();
    }

    private void DrawGameMaster(Rect rect, PerunMode mode)
    {
        GUILayout.BeginArea(rect);
        Theme.Section(TitleGameMaster, Theme.SectionGameMaster);
        Rect grid = GridRect(rect.width);
        bool actionable = !_watchOnly;

        if (GUI.Button(Cell(grid, 0, 0), _labels[(int)Tile.FlyTo], Theme.Tile))
        {
            mode.FocusSelected();
        }
        bool locked = mode.Camera.Following != null;
        if (GUI.Toggle(Cell(grid, 1, 0), locked, _labels[(int)Tile.LockCam], Theme.Tile) != locked)
        {
            mode.ToggleLock();
        }
        GUI.enabled = _canControl;
        if (GUI.Button(Cell(grid, 2, 0), _labels[(int)Tile.Control], Theme.Tile))
        {
            mode.RequestControl();
        }
        GUI.enabled = actionable;
        if (GUI.Button(Cell(grid, 3, 0), _labels[(int)Tile.Heal], Theme.Tile))
        {
            mode.HealSelection();
        }
        bool teleporting = mode.TeleportArmed;
        if (GUI.Toggle(Cell(grid, 0, 1), teleporting, _labels[(int)Tile.Teleport], Theme.Tile) && !teleporting)
        {
            mode.ArmTeleport();
        }
        GUI.enabled = true;
        if (GUI.Button(Cell(grid, 1, 1), _labels[(int)Tile.Deselect], Theme.Tile))
        {
            mode.Picker.ClearSelection();
        }
        GUI.enabled = actionable;
        if (GUI.Button(Cell(grid, 2, 1), _labels[(int)Tile.Remove], Theme.DangerTile))
        {
            mode.RemoveSelection(false);
        }
        if (GUI.Button(Cell(grid, 3, 1), _labels[(int)Tile.Kill], Theme.DangerTile))
        {
            mode.RemoveSelection(true);
        }
        GUI.enabled = true;
        GUILayout.EndArea();
    }

    private void DrawOrders(Rect rect, PerunMode mode)
    {
        GUILayout.BeginArea(rect);
        Theme.Section(_ordersTitle, Theme.SectionOrders);
        Rect grid = GridRect(rect.width);
        bool actionable = !_watchOnly;

        GUI.enabled = actionable;
        bool moving = mode.MoveArmed;
        if (GUI.Toggle(Cell(grid, 0, 0), moving, _labels[(int)Tile.Move], Theme.OrderTile) && !moving)
        {
            mode.ArmMove();
        }
        if (GUI.Button(Cell(grid, 1, 0), _labels[(int)Tile.Halt], Theme.OrderTile))
        {
            mode.HaltSelection();
        }

        GUI.enabled = actionable && _canOrders;
        bool patrolling = mode.PatrolArmed;
        if (GUI.Toggle(Cell(grid, 2, 0), patrolling, _labels[(int)Tile.Patrol], Theme.OrderTile) && !patrolling)
        {
            mode.ArmPatrol();
        }
        bool following = mode.FollowArmed;
        if (GUI.Toggle(Cell(grid, 3, 0), following, _labels[(int)Tile.Follow], Theme.OrderTile) && !following)
        {
            mode.ArmFollow();
        }

        StanceTile(grid, 0, Tile.Stand, OrderStance.Stand, mode);
        StanceTile(grid, 1, Tile.Crouch, OrderStance.Crouch, mode);
        StanceTile(grid, 2, Tile.Prone, OrderStance.Prone, mode);

        GUI.enabled = actionable && _canOrders && _anyGrenade;
        bool grenade = mode.GrenadeArmed;
        if (GUI.Toggle(Cell(grid, 4, 0), grenade, _labels[(int)Tile.Grenade], Theme.OrderTile) && !grenade)
        {
            mode.ArmGrenade();
        }
        GUI.enabled = actionable && _canOrders;
        bool defending = mode.DefendArmed;
        bool defend = GUI.Toggle(Cell(grid, 4, 1), defending, _labels[(int)Tile.Defend], Theme.OrderTile);
        if (defend && !defending)
        {
            mode.ArmDefend();
        }
        else if (!defend && defending)
        {
            mode.DisarmDefend();
        }
        GUI.enabled = actionable && _canOrders && _anyMeds;
        if (GUI.Button(Cell(grid, 3, 1), _labels[(int)Tile.HealOrder], Theme.OrderTile))
        {
            mode.HealOrderSelection();
        }
        GUI.enabled = true;
        GUILayout.EndArea();
    }

    private void StanceTile(Rect grid, int column, Tile tile, OrderStance stance, PerunMode mode)
    {
        bool on = _stance == stance;
        if (GUI.Toggle(Cell(grid, column, 1), on, _labels[(int)tile], Theme.OrderTile) && !on)
        {
            mode.SetStance(stance);
        }
    }

    private float GridWidth(int columns) => _tileWidth * columns + TileSpacing * (columns - 1);

    private static Rect GridRect(float width) =>
        GUILayoutUtility.GetRect(width, TileHeight * 2f + TileSpacing);

    private Rect Cell(Rect grid, int column, int row) =>
        new(grid.x + column * (_tileWidth + TileSpacing), grid.y + row * (TileHeight + TileSpacing), _tileWidth, TileHeight);
}
