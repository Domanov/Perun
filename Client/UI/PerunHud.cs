using System;
using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.HealthSystem;
using Perun.Client.Mode;
using Perun.Client.Orders;
using Perun.Client.Units;
using Perun.Client.View;
using UnityEngine;
using static Perun.Client.UI.Constants.PerunHud;
using static Perun.Client.UI.Constants.Markup;

namespace Perun.Client.UI;

internal enum AssetTab
{
    Units,
    Environment,
    Arsenal,
    Events
}

// Too large for one class (top bar, dock, selection card, entity list, help, messages). Splitting it
// needs the IMGUI layout rule kept across panels (control counts change only on Layout), so it is
// left as one class until it can be retested panel by panel in game.
internal sealed class PerunHud
{
    private const float StatusRefresh = 0.1f;
    private const float LabelPruneInterval = 5f;
    private const float Gap = 10f;
    private const float TopHeight = 34f;
    private const float StatusHeight = 26f;
    private const float LeftWidth = 260f;
    private const float RightWidth = 340f;
    private const float ListRailWidth = 44f;
    private const float ListRailHeight = 64f;
    private const float DockRailWidth = 64f;
    private const float DockRailButtonHeight = 40f;
    private const int DockRailButtons = 4;

    private static readonly GUILayoutOption[] TitleOptions = { GUILayout.Width(70f), GUILayout.ExpandHeight(true) };
    private static readonly GUILayoutOption[] ListToggleOptions = { GUILayout.Width(58f), GUILayout.ExpandHeight(true) };
    private static readonly GUILayoutOption[] CommandToggleOptions = { GUILayout.Width(82f), GUILayout.ExpandHeight(true) };
    private static readonly GUILayoutOption[] DockToggleOptions = { GUILayout.Width(58f), GUILayout.ExpandHeight(true) };
    private static readonly GUILayoutOption[] StatusToggleOptions = { GUILayout.Width(68f), GUILayout.ExpandHeight(true) };
    private static readonly GUILayoutOption[] VisionOptions = { GUILayout.Width(160f), GUILayout.ExpandHeight(true) };
    private static readonly GUILayoutOption[] PauseOptions = { GUILayout.Width(120f), GUILayout.ExpandHeight(true) };
    private static readonly GUILayoutOption[] HideOptions = { GUILayout.Width(78f), GUILayout.ExpandHeight(true) };
    private static readonly GUILayoutOption[] HelpOptions = { GUILayout.Width(88f), GUILayout.ExpandHeight(true) };
    private static readonly GUILayoutOption[] ReturnOptions = { GUILayout.Width(116f), GUILayout.ExpandHeight(true) };
    private static readonly GUILayoutOption[] RailOptions = { GUILayout.Height(DockRailButtonHeight) };
    private const int MaxJobsShown = 3;
    private const float JobHeight = 44f;
    private const int StrikeAreaDotsPerEdge = 12;
    private static readonly Color StrikeAreaColor = new(1f, 0.35f, 0.2f, 0.9f);
    private const float OrderDotSpacing = 1.5f;
    private const int OrderMaxDots = 60;
    private const float OrderDotSize = 4f;
    private const float RoutePointSize = 9f;
    private const int CircleMinDots = 24;
    private const int CircleMaxDots = 96;
    private const float EditorWidth = 640f;
    private const float EditorMinWidth = 480f;
    private static readonly string[] Spinner = { SpinnerFrameOne, SpinnerFrameTwo, SpinnerFrameThree, SpinnerFrameFour };

    private sealed class LabelCache
    {
        public int Key = -1;
        public string Text;
        public float Width;
        public int RelationVersion = -1;
        public Attitude Relation;
    }

    private const float RelationRefresh = 1f;
    private const float LabelMarginX = 150f;
    private const float LabelMarginY = 30f;
    private static readonly Color[] AttitudeColors = BuildAttitudeColors();

    private readonly Dictionary<Player, LabelCache> _labels = new();
    private readonly GUIContent _measure = new();
    private string _moreQueued = "";
    private int _moreQueuedCount = -1;
    private Player _relationSubject;
    private int _relationHostility = -1;
    private int _relationVersion;
    private float _nextRelation;
    private readonly List<Player> _labelGone = new();
    private readonly StringBuilder _builder = new(512);
    private readonly PerunMode _mode;
    private readonly WeatherPanel _weather = new();
    private readonly SpawnPanel _spawn = new();
    private readonly EntityPanel _entities = new();
    private readonly ArsenalPanel _arsenal = new();
    private readonly EventsPanel _events = new();
    private readonly CommandBar _command = new();
    private readonly List<Rect> _uiRects = new();

    private static readonly HashSet<string> TextControls = new()
    {
        Constants.SpawnPanel.ControlSearch, Constants.GroupsPanel.ControlSearch, Constants.ArsenalPanel.ControlSearch, Constants.ArsenalPanel.ControlName,
        Constants.GroupEditor.ControlName, Constants.GroupEditor.ControlSearch
    };

    private float _nextLabelPrune;
    private float _nextStatus;
    private string _statusLeft = "";
    private string _statusRight = "";
    private string _topInfo = "";
    private string _listRail = "";
    private int _listRailCount = -1;
    private string _help;
    private GameWorld _labelWorld;
    private WildSpawnType _ghostRole;
    private int _ghostCount = -1;
    private bool _ghostReady;
    private string _ghost;
    private GroupPlan _ghostGroup;
    private bool _ghostGroupReady;
    private float _ghostSpacing;
    private string _groupGhost;
    private GroupPlan _previewPlan;
    private int _previewColorVersion = -1;
    private readonly List<Color> _previewColors = new();
    private readonly List<Color> _teleportColors = new();
    private int _teleportPreviewCount = -1;
    private int _teleportPreviewColorVersion = -1;

    private bool _dockOpen = true;
    private AssetTab _tab = AssetTab.Units;
    private int _pendingTab = -1;
    private bool _pendingClose;
    private bool _pendingHelp;
    private bool _pendingListToggle;
    private int _pendingPanels;
    private bool _commandShown;
    private bool _editorShown;
    private float _loadingHeight;
    private readonly string[] _jobText = new string[MaxJobsShown];
    private readonly int[] _jobKey = new int[MaxJobsShown];
    private Vector2 _envScroll;

    private GUIStyle _label;
    private GUIStyle _marker;
    private readonly List<Vector3> _grenadeThrowers = new();
    private readonly List<Vector3> _grenadeTargets = new();
    private GUIStyle _label2;
    private GUIStyle _banner;

    private string _returnLabel;
    private string _hint;
    private string _controlKey;
    private Player _controlHintFor;
    private string _controlHintText = "";

    public PerunHud(PerunMode mode)
    {
        _mode = mode;
        Plugin.ToggleKey.SettingChanged += (_, _) => RefreshKeyLabels();
        Plugin.TiltKey.SettingChanged += (_, _) => RefreshKeyLabels();
        Plugin.ControlKey.SettingChanged += (_, _) => RefreshKeyLabels();
        RefreshKeyLabels();
    }

    private void RefreshKeyLabels()
    {
        string toggle = Plugin.ToggleKey.Value.ToString();
        _help = string.Format(LabelHelp, Plugin.TiltKey.Value, toggle, Plugin.ControlKey.Value);
        _returnLabel = string.Format(ChipReturn, toggle);
        _hint = string.Format(LabelHelpHint, toggle);
        _controlKey = toggle;
        _controlHintFor = null;
    }

    public SpawnPanel Spawn => _spawn;

    public EventsPanel Events => _events;

    public static bool MouseOverUi { get; private set; }

    public static bool Typing { get; private set; }

    public static bool InputBlocked => Typing || Compat.ConfigManagerCompat.WindowOpen;

    public static bool PointerBlocked => MouseOverUi || Compat.ConfigManagerCompat.WindowOpen;

    public bool Hidden { get; set; }

    public bool HelpVisible { get; set; }

    public static void ReleaseInput()
    {
        if (Typing)
        {
            GUIUtility.keyboardControl = 0;
        }
        Typing = false;
        MouseOverUi = false;
    }

    public bool HasMessage => !string.IsNullOrEmpty(_mode.Message) && Time.time < _mode.MessageUntil;

    private bool DockOpen => Plugin.ShowDock.Value && _dockOpen;

    public void TogglePanel(HudPanel panel) => _pendingPanels |= 1 << (int)panel;

    public void ToggleTab(AssetTab tab)
    {
        if (DockOpen && _tab == tab)
        {
            _dockOpen = false;
        }
        else
        {
            Plugin.ShowDock.Value = true;
            _dockOpen = true;
            _tab = tab;
        }
        _spawn.Visible = DockOpen && _tab == AssetTab.Units;
        _events.Visible = DockOpen && _tab == AssetTab.Events;
    }

    public void Draw()
    {
        EnsureStyles();
        Theme.Ensure();
        Event current = Event.current;

        if (_mode.Controlling)
        {
            ReleaseInput();
            if (current.type == EventType.Repaint)
            {
                DrawControlHint();
                DrawBanners(false);
            }
            return;
        }

        if (!_mode.Active || Hidden)
        {
            if (Typing)
            {
                GUIUtility.keyboardControl = 0;
            }
            Typing = false;
            MouseOverUi = false;
            if (!_mode.Active)
            {
                _spawn.Visible = false;
            }
            if (current.type == EventType.Repaint)
            {
                DrawBanners(!_mode.Active);
            }
            return;
        }

        if (current.type == EventType.Layout)
        {
            ApplyPending();
            if (Time.unscaledTime >= _nextStatus)
            {
                _nextStatus = Time.unscaledTime + StatusRefresh;
                BuildStatus(_mode.Picker);
            }
        }

        if (Typing && current.type == EventType.KeyDown && (current.keyCode == KeyCode.Escape || current.keyCode == KeyCode.Return || current.keyCode == KeyCode.KeypadEnter))
        {
            GUIUtility.keyboardControl = 0;
            current.Use();
        }
        else if (_editorShown && current.type == EventType.KeyDown && current.keyCode == KeyCode.Escape)
        {
            _spawn.Editor.RequestClose();
            current.Use();
        }

        Layout(out Rect top, out Rect left, out Rect command, out Rect right, out Rect status, out Rect help, out Rect editor);

        if (Typing && current.type == EventType.MouseDown && !Over(current.mousePosition))
        {
            GUIUtility.keyboardControl = 0;
        }

        if (current.type == EventType.Repaint)
        {
            DrawWorld();
        }

        DrawTopBar(top);
        if (Plugin.ShowEntityList.Value)
        {
            DrawLeft(left);
        }
        if (_commandShown)
        {
            _command.Draw(command, _mode);
        }
        if (Plugin.ShowDock.Value)
        {
            if (_dockOpen)
            {
                DrawDock(right);
            }
            else
            {
                DrawDockRail(right);
            }
        }
        if (_editorShown)
        {
            _spawn.Editor.Draw(editor);
        }
        if (Plugin.ShowStatusBar.Value)
        {
            DrawStatus(status);
        }
        if (HelpVisible)
        {
            DrawHelp(help);
        }

        if (current.type == EventType.Repaint)
        {
            DrawLoading(top);
            DrawBanners(false);
            MouseOverUi = Over(current.mousePosition);
            string focused = GUIUtility.keyboardControl != 0 ? GUI.GetNameOfFocusedControl() : null;
            Typing = focused != null && TextControls.Contains(focused);
        }
    }

    private void ApplyPending()
    {
        if (_pendingPanels != 0)
        {
            FlipPanel(HudPanel.List, Plugin.ShowEntityList);
            FlipPanel(HudPanel.Command, Plugin.ShowCommandBar);
            FlipPanel(HudPanel.Dock, Plugin.ShowDock);
            FlipPanel(HudPanel.Status, Plugin.ShowStatusBar);
            _pendingPanels = 0;
        }
        if (_pendingListToggle)
        {
            _pendingListToggle = false;
            Plugin.EntityListCollapsed.Value = !Plugin.EntityListCollapsed.Value;
        }
        if (_pendingTab >= 0)
        {
            ToggleTab((AssetTab)_pendingTab);
            _pendingTab = -1;
        }
        if (_pendingHelp)
        {
            _pendingHelp = false;
            HelpVisible = !HelpVisible;
        }
        if (_pendingClose)
        {
            _pendingClose = false;
            _dockOpen = false;
            _spawn.Visible = false;
            _events.Visible = false;
        }
        _commandShown = Plugin.ShowCommandBar.Value && _mode.Picker.Selection.Count > 0;
        _spawn.Visible = DockOpen && _tab == AssetTab.Units;
        _events.Visible = DockOpen && _tab == AssetTab.Events;
        _spawn.BadgeTarget = _mode.Picker.Selected;
        _spawn.Editor.ApplyPending();
        // Decided once per frame: the dock switches its own sub-tab later in this Layout pass.
        _editorShown = _spawn.GroupsVisible && _spawn.Editor.IsOpen;
    }

    private void FlipPanel(HudPanel panel, ConfigEntry<bool> entry)
    {
        if ((_pendingPanels & (1 << (int)panel)) != 0)
        {
            entry.Value = !entry.Value;
        }
    }

    private void Layout(out Rect top, out Rect left, out Rect command, out Rect right, out Rect status, out Rect help, out Rect editor)
    {
        float width = Screen.width;
        float height = Screen.height;
        float body = TopHeight + Gap * 2f;
        bool listShown = Plugin.ShowEntityList.Value;
        bool dockShown = Plugin.ShowDock.Value;

        top = new Rect(Gap, Gap, width - Gap * 2f, TopHeight);
        status = new Rect(Gap, height - StatusHeight - Gap * 0.5f, width - Gap * 2f, StatusHeight);
        float floor = Plugin.ShowStatusBar.Value ? status.y - Gap : height - Gap;

        float contentLeft = Gap;
        left = new Rect(Gap, body, 0f, 0f);
        if (listShown)
        {
            left = Plugin.EntityListCollapsed.Value
                ? new Rect(Gap, body, ListRailWidth, ListRailHeight)
                : new Rect(Gap, body, LeftWidth, Mathf.Max(120f, floor - body));
            contentLeft = left.xMax + Gap;
        }

        float commandTop = _commandShown ? floor - CommandBar.Height : floor;
        float contentRight = width - Gap;
        right = new Rect(width - Gap, body, 0f, 0f);
        if (dockShown)
        {
            if (_dockOpen)
            {
                right = new Rect(width - RightWidth - Gap, body, RightWidth, Mathf.Max(200f, (_commandShown ? commandTop - Gap : floor) - body));
            }
            else
            {
                right = new Rect(width - DockRailWidth - Gap, body, DockRailWidth, DockRailButtons * (DockRailButtonHeight + 4f) + 12f);
                contentRight = right.x - Gap;
            }
        }
        command = new Rect(contentLeft, commandTop, Mathf.Max(0f, contentRight - contentLeft), CommandBar.Height);

        help = new Rect(width / 2f - 330f, height / 2f - 180f, 660f, 360f);

        float editorRight = right.x - Gap;
        float editorWidth = Mathf.Min(EditorWidth, editorRight - contentLeft);
        if (editorWidth < EditorMinWidth)
        {
            editorWidth = Mathf.Min(EditorWidth, editorRight - Gap);
        }
        editor = new Rect(editorRight - editorWidth, body, editorWidth, Mathf.Min(right.height, EditorWidth));

        _uiRects.Clear();
        _uiRects.Add(top);
        if (listShown)
        {
            _uiRects.Add(left);
        }
        if (_commandShown)
        {
            _uiRects.Add(command);
        }
        if (dockShown)
        {
            _uiRects.Add(right);
        }
        if (_editorShown)
        {
            _uiRects.Add(editor);
        }
        if (Plugin.ShowStatusBar.Value)
        {
            _uiRects.Add(status);
        }
        if (HelpVisible)
        {
            _uiRects.Add(help);
        }
    }

    private bool Over(Vector2 mouse)
    {
        for (int i = 0; i < _uiRects.Count; i++)
        {
            if (_uiRects[i].Contains(mouse))
            {
                return true;
            }
        }
        return false;
    }

    private void DrawTopBar(Rect rect)
    {
        GUI.Box(rect, GUIContent.none, Theme.Bar);
        GUILayout.BeginArea(new Rect(rect.x + 10f, rect.y + 4f, rect.width - 20f, rect.height - 8f));
        GUILayout.BeginHorizontal();
        GUILayout.Label(LabelTitle, Theme.Title, TitleOptions);
        GUILayout.Label(_topInfo, Theme.BarText, Theme.ExpandHeightOptions);
        GUILayout.Space(8f);
        PanelToggle(HudPanel.List, Plugin.ShowEntityList.Value, ChipPanelList, ListToggleOptions);
        PanelToggle(HudPanel.Command, Plugin.ShowCommandBar.Value, ChipPanelCommand, CommandToggleOptions);
        PanelToggle(HudPanel.Dock, Plugin.ShowDock.Value, ChipPanelDock, DockToggleOptions);
        PanelToggle(HudPanel.Status, Plugin.ShowStatusBar.Value, ChipPanelStatus, StatusToggleOptions);
        GUILayout.FlexibleSpace();

        if (GUILayout.Toggle(View.RtsVision.On, View.RtsVision.Label, Theme.Tab, VisionOptions) != View.RtsVision.On)
        {
            View.RtsVision.Cycle();
        }

        bool paused = WorldPause.Paused;
        if (GUILayout.Toggle(paused, paused ? ChipResume : ChipPause, Theme.Tab, PauseOptions) != paused)
        {
            _mode.TogglePause();
        }
        if (GUILayout.Button(ChipHide, Theme.Button, HideOptions))
        {
            Hidden = true;
        }
        if (GUILayout.Toggle(HelpVisible, ChipHelp, Theme.Tab, HelpOptions) != HelpVisible)
        {
            _pendingHelp = true;
        }
        if (GUILayout.Button(_returnLabel, Theme.DangerButton, ReturnOptions))
        {
            _mode.RequestExit();
        }
        GUILayout.EndHorizontal();
        GUILayout.EndArea();
    }

    private void PanelToggle(HudPanel panel, bool on, string label, GUILayoutOption[] options)
    {
        if (GUILayout.Toggle(on, label, Theme.Tab, options) != on)
        {
            TogglePanel(panel);
        }
    }

    private void DrawLeft(Rect rect)
    {
        GUI.Box(rect, GUIContent.none, Theme.Panel);
        if (Plugin.EntityListCollapsed.Value)
        {
            if (GUI.Button(new Rect(rect.x + 4f, rect.y + 4f, rect.width - 8f, rect.height - 8f), _listRail, Theme.RailButton))
            {
                _pendingListToggle = true;
            }
            return;
        }

        GUILayout.BeginArea(new Rect(rect.x + 8f, rect.y + 8f, rect.width - 16f, rect.height - 16f));
        if (_entities.DrawContent(_mode))
        {
            _pendingListToggle = true;
        }
        GUILayout.EndArea();
    }

    private void DrawDock(Rect rect)
    {
        GUI.Box(rect, GUIContent.none, Theme.Panel);
        GUILayout.BeginArea(new Rect(rect.x + 8f, rect.y + 6f, rect.width - 16f, rect.height - 12f));

        GUILayout.BeginHorizontal();
        bool units = _tab == AssetTab.Units;
        bool environment = _tab == AssetTab.Environment;
        bool arsenal = _tab == AssetTab.Arsenal;
        bool events = _tab == AssetTab.Events;
        if (GUILayout.Toggle(units, ChipUnits, Theme.Tab) != units)
        {
            _pendingTab = (int)AssetTab.Units;
        }
        if (GUILayout.Toggle(environment, ChipEnvironment, Theme.Tab) != environment)
        {
            _pendingTab = (int)AssetTab.Environment;
        }
        if (GUILayout.Toggle(arsenal, ChipArsenal, Theme.Tab) != arsenal)
        {
            _pendingTab = (int)AssetTab.Arsenal;
        }
        if (GUILayout.Toggle(events, ChipEvents, Theme.Tab) != events)
        {
            _pendingTab = (int)AssetTab.Events;
        }
        if (GUILayout.Button(GlyphDrawerExpand, Theme.Chevron, Theme.CloseButtonOptions))
        {
            _pendingClose = true;
        }
        GUILayout.EndHorizontal();

        GUILayout.Space(6f);
        if (_tab == AssetTab.Units)
        {
            _spawn.DrawContent();
        }
        else if (_tab == AssetTab.Arsenal)
        {
            _arsenal.DrawContent(_mode.Picker.Selection, _spawn.Chosen, _spawn.RoleName);
        }
        else if (_tab == AssetTab.Events)
        {
            _events.DrawContent();
        }
        else
        {
            _envScroll = GUILayout.BeginScrollView(_envScroll, false, false, GUIStyle.none, GUI.skin.verticalScrollbar);
            _weather.DrawContent();
            GUILayout.EndScrollView();
        }

        GUILayout.EndArea();
    }

    private void DrawDockRail(Rect rect)
    {
        GUI.Box(rect, GUIContent.none, Theme.Panel);
        GUILayout.BeginArea(new Rect(rect.x + 6f, rect.y + 6f, rect.width - 12f, rect.height - 12f));
        if (GUILayout.Button(RailUnits, Theme.RailButton, RailOptions))
        {
            _pendingTab = (int)AssetTab.Units;
        }
        if (GUILayout.Button(RailEnvironment, Theme.RailButton, RailOptions))
        {
            _pendingTab = (int)AssetTab.Environment;
        }
        if (GUILayout.Button(RailArsenal, Theme.RailButton, RailOptions))
        {
            _pendingTab = (int)AssetTab.Arsenal;
        }
        if (GUILayout.Button(RailEvents, Theme.RailButton, RailOptions))
        {
            _pendingTab = (int)AssetTab.Events;
        }
        GUILayout.EndArea();
    }

    private void DrawStatus(Rect rect)
    {
        GUI.Box(rect, GUIContent.none, Theme.Bar);
        GUI.Label(new Rect(rect.x, rect.y, rect.width * 0.75f, rect.height), _statusLeft, Theme.BarText);
        GUI.Label(rect, _statusRight, Theme.BarTextRight);
    }

    private void DrawHelp(Rect rect)
    {
        GUI.Box(rect, GUIContent.none, Theme.Panel);
        GUILayout.BeginArea(new Rect(rect.x + 14f, rect.y + 12f, rect.width - 28f, rect.height - 24f));
        GUILayout.Label(LabelControls, Theme.Header);
        GUILayout.Space(6f);
        GUILayout.Label(_help, Theme.Label);
        GUILayout.FlexibleSpace();
        if (GUILayout.Button(ChipCloseHelp, Theme.Button))
        {
            _pendingHelp = true;
        }
        GUILayout.EndArea();
    }

    private void DrawBanners(bool showPause)
    {
        if (showPause && WorldPause.Paused)
        {
            GUI.Label(new Rect(Screen.width / 2f - 200f, 40f, 400f, 34f), _mode.Active ? LabelPausedHost : LabelPausedClient, _banner);
        }

        if (HasMessage)
        {
            float y = _mode.Active && !Hidden ? TopHeight + Gap * 2f + 4f + _loadingHeight : 80f;
            GUI.Label(new Rect(Screen.width / 2f - 260f, y, 520f, 28f), _mode.Message, Theme.Toast);
        }

        if (_mode.Active && !Hidden && WorldPause.Paused)
        {
            float t = 3f;
            Color edge = new(Theme.Accent.r, Theme.Accent.g, Theme.Accent.b, 0.6f);
            Theme.Rect(new Rect(0f, 0f, Screen.width, t), edge);
            Theme.Rect(new Rect(0f, Screen.height - t, Screen.width, t), edge);
            Theme.Rect(new Rect(0f, 0f, t, Screen.height), edge);
            Theme.Rect(new Rect(Screen.width - t, 0f, t, Screen.height), edge);
        }
    }

    private void DrawControlHint()
    {
        Player bot = _mode.ControlledBot;
        if (bot != _controlHintFor || _controlHintText.Length == 0)
        {
            _controlHintFor = bot;
            string name = bot?.Profile != null ? bot.Profile.Nickname : LabelABot;
            _controlHintText = string.Format(LabelControlBar, name, _controlKey, Plugin.CrateKey.Value);
        }
        GUI.Label(new Rect(Screen.width / 2f - 280f, 6f, 560f, 24f), _controlHintText, Theme.Toast);
    }

    private void DrawLoading(Rect top)
    {
        IReadOnlyList<IJobView> jobs = Commands.Jobs;
        int shown = Mathf.Min(jobs.Count, MaxJobsShown);
        if (shown == 0)
        {
            _loadingHeight = 0f;
            return;
        }

        float width = 480f;
        float height = 10f + shown * JobHeight + (jobs.Count > shown ? 16f : 0f);
        Rect box = new(Screen.width / 2f - width / 2f, top.yMax + Gap, width, height);
        _loadingHeight = height + 6f;

        GUI.Box(box, GUIContent.none, Theme.Panel);
        Theme.Rect(new Rect(box.x, box.y, box.width, 2f), Theme.Accent);

        float now = Time.realtimeSinceStartup;
        string spin = Spinner[(int)(now * 8f) % Spinner.Length];
        for (int i = 0; i < shown; i++)
        {
            IJobView job = jobs[i];
            Rect row = new(box.x + 12f, box.y + 8f + i * JobHeight, box.width - 24f, JobHeight - 6f);
            GUI.Label(new Rect(row.x, row.y, 20f, 20f), spin, Theme.Title);
            GUI.Label(new Rect(row.x + 22f, row.y, row.width - 22f, 20f), JobLine(i, job), Theme.Label);
            DrawProgress(new Rect(row.x, row.y + 23f, row.width, 8f), job.Progress, job.IsSpawn ? Theme.Accent : Theme.Dim, now);
        }

        if (jobs.Count > shown)
        {
            int more = jobs.Count - shown;
            if (more != _moreQueuedCount)
            {
                _moreQueuedCount = more;
                _moreQueued = string.Format(LabelMoreQueued, more);
            }
            GUI.Label(new Rect(box.x + 12f, box.yMax - 20f, box.width - 24f, 16f), _moreQueued, Theme.Small);
        }
    }

    private string JobLine(int slot, IJobView job)
    {
        int percent = job.Progress >= 0f ? Mathf.RoundToInt(job.Progress * 100f) : -1;
        int seconds = Mathf.FloorToInt(job.Elapsed);
        int key = ((int)job.Stage) | ((percent + 1) << 3) | (job.Created << 11) | (seconds << 17) | (job.IsSpawn ? 1 << 30 : 0);
        if (_jobKey[slot] != key || _jobText[slot] == null)
        {
            _jobKey[slot] = key;
            string stage = job.Stage switch
            {
                LoadStage.Waiting => LabelQueued,
                LoadStage.Server => LabelFetchingProfilesFrom,
                LoadStage.Gear => string.Format(LabelLoadingGear, percent),
                LoadStage.Creating => string.Format(LabelSpawning, job.Created, job.Total),
                _ => LabelDone
            };
            string title = job.IsSpawn ? $"{MarkupBoldOpen}{MarkupColorOpen}{ColorAccent}>{job.Title}{MarkupColorEnd}{MarkupBoldEnd}" : string.Format(LabelInAdvance, job.Title);
            _jobText[slot] = $"{title}  ·  {stage}  {MarkupColorOpen}{ColorMuted}>{seconds} s{MarkupColorEnd}";
        }
        return _jobText[slot];
    }

    private static void DrawProgress(Rect rect, float progress, Color color, float now)
    {
        Theme.Rect(rect, new Color(1f, 1f, 1f, 0.08f));
        if (progress >= 0f)
        {
            Theme.Rect(new Rect(rect.x, rect.y, rect.width * Mathf.Clamp01(progress), rect.height), color);
            return;
        }

        float segment = rect.width * 0.28f;
        float travel = rect.width + segment;
        float x = rect.x - segment + Mathf.Repeat(now * 0.7f, 1f) * travel;
        float left = Mathf.Max(rect.x, x);
        float right = Mathf.Min(rect.xMax, x + segment);
        if (right > left)
        {
            Theme.Rect(new Rect(left, rect.y, right - left, rect.height), new Color(color.r, color.g, color.b, 0.85f));
        }
    }

    private void DrawWorld()
    {
        Camera camera = _mode.ViewCamera;
        if (camera == null)
        {
            return;
        }

        CursorPicker picker = _mode.Picker;
        DrawSelectionBrackets(camera, picker, _mode);
        DrawLeaders(camera, picker);
        if (_spawn.Linking && Singleton<GameWorld>.Instantiated)
        {
            DrawLinks(camera, picker, Singleton<GameWorld>.Instance);
        }

        DrawReturnPoint(camera);

        if (Plugin.ShowLabels.Value && Singleton<GameWorld>.Instantiated)
        {
            DrawLabels(camera, picker, Singleton<GameWorld>.Instance);
        }

        IReadOnlyList<Player> selected = picker.Selection;
        for (int i = 0; i < selected.Count; i++)
        {
            Player unit = selected[i];
            if (!Commands.TryGetOrder(unit, out Vector3 target, out _, out bool forcedOrder))
            {
                continue;
            }
            if (Plugin.OrderLines.Value)
            {
                DrawOrderLine(camera, unit, target, forcedOrder);
            }
            if (CursorPicker.ToScreen(camera, target, out Vector2 destination))
            {
                GUI.Label(new Rect(destination.x - 20f, destination.y - 20f, 40f, 40f), forcedOrder ? MarkerForced : MarkerMove, _marker);
            }
        }

        DrawGrenadeTargets(camera);

        if (picker.Circling)
        {
            Color previous = GUI.color;
            GUI.color = Theme.Order;
            DottedCircle(camera, picker.CircleCenter, picker.CircleRadius);
            GUI.color = previous;
        }

        if (picker.Dragging)
        {
            Color tint = Plugin.SelectionColor.Value;
            Rect drag = picker.DragRect;
            Theme.Rect(drag, new Color(tint.r, tint.g, tint.b, 0.15f));
            FrameRect(drag, 2f, new Color(0f, 0f, 0f, 0.6f), 1f);
            FrameRect(drag, 1.5f, tint, 0f);
        }

        if (_spawn.Armed && !MouseOverUi)
        {
            Vector3 cursorPosition = Input.mousePosition;
            string ghost;
            GroupPlan group = _spawn.Group;
            if (group != null)
            {
                ghost = picker.HasNavPoint || picker.Turning ? GroupGhost(group, _spawn.GroupReady) : LabelCantPlace;
                if (picker.HasNavPoint || picker.Turning)
                {
                    DrawGroupPreview(camera, picker, group);
                }
            }
            else
            {
                bool ready = Commands.ReadyCount(_spawn.Role, _spawn.Difficulty) >= _spawn.Count;
                ghost = picker.HasNavPoint ? Ghost(_spawn.RoleName, _spawn.Role, _spawn.Count, ready) : LabelCantPlace;
            }
            GUI.Label(new Rect(cursorPosition.x + 14f, Screen.height - cursorPosition.y - 8f, 300f, 22f), ghost, _label2);
        }

        if (_events.Armed && !MouseOverUi && picker.HasNavPoint)
        {
            DrawStrikeArea(camera, picker.NavPoint, _events.Area);
        }

        if (_mode.TeleportArmed)
        {
            if (!MouseOverUi && (picker.HasNavPoint || picker.Turning))
            {
                DrawTeleportPreview(camera, picker);
            }
        }
        else
        {
            _teleportPreviewCount = -1;
        }
    }

    private string Ghost(string name, WildSpawnType role, int count, bool ready)
    {
        if (role != _ghostRole || count != _ghostCount || ready != _ghostReady)
        {
            _ghostRole = role;
            _ghostCount = count;
            _ghostReady = ready;
            _ghost = ready ? string.Format(LabelReady, name, count) : string.Format(LabelNeedsLoadingFirst, name, count);
        }
        return _ghost;
    }

    private string GroupGhost(GroupPlan group, bool ready)
    {
        float spacing = _mode.GroupSpacing;
        if (!ReferenceEquals(group, _ghostGroup) || ready != _ghostGroupReady || spacing != _ghostSpacing || _groupGhost == null)
        {
            _ghostGroup = group;
            _ghostGroupReady = ready;
            _ghostSpacing = spacing;
            _groupGhost = ready
                ? string.Format(LabelGroupReady, group.Name, group.CountText, spacing)
                : string.Format(LabelGroupNeedsLoading, group.Name, group.CountText, spacing);
        }
        return _groupGhost;
    }

    // One dot per member at most, where the wedge would put it; navmesh snapping is left to the spawn.
    private void DrawGroupPreview(Camera camera, CursorPicker picker, GroupPlan group)
    {
        if (!ReferenceEquals(group, _previewPlan) || _previewColorVersion != BotKinds.ColorVersion)
        {
            _previewPlan = group;
            _previewColorVersion = BotKinds.ColorVersion;
            _previewColors.Clear();
            for (int n = 0; n < group.Members.Count; n++)
            {
                GroupMember member = group.InSpawnOrder(n);
                Color color = ColorOf(member.Role);
                for (int i = n == 0 ? Mathf.Max(member.Max, 1) : member.Max; i > 0; i--)
                {
                    _previewColors.Add(color);
                }
            }
        }

        DrawWedge(camera, picker, _previewColors, true);
    }

    // Same order as Teleporting.Teleport with a yaw: the selection minus your own character.
    private void DrawTeleportPreview(Camera camera, CursorPicker picker)
    {
        IReadOnlyList<Player> selection = picker.Selection;
        if (selection.Count != _teleportPreviewCount || _teleportPreviewColorVersion != BotKinds.ColorVersion)
        {
            _teleportPreviewCount = selection.Count;
            _teleportPreviewColorVersion = BotKinds.ColorVersion;
            _teleportColors.Clear();
            for (int i = 0; i < selection.Count; i++)
            {
                Player unit = selection[i];
                if (unit != null && !unit.IsYourPlayer)
                {
                    _teleportColors.Add(Plugin.KindColors.TryGetValue(BotKinds.Classify(unit), out var entry) ? entry.Value : Color.white);
                }
            }
        }
        DrawWedge(camera, picker, _teleportColors, false);
    }

    private void DrawOrderLine(Camera camera, Player unit, Vector3 target, bool forced)
    {
        _dot ??= Dot(32);
        Color previous = GUI.color;
        GUI.color = forced ? Theme.Accent : Theme.Order;
        DottedLine(camera, unit.Position, target);

        BotOwner bot = unit.AIData?.BotOwner;
        if (!OrderService.TryGet(bot, out MoveOrder order))
        {
            GUI.color = previous;
            return;
        }
        if (order.Defend)
        {
            DottedCircle(camera, order.Center, order.Radius);
        }
        if (order.Route != null && order.Route.Length > 1)
        {
            Vector3[] route = order.Route;
            for (int i = 1; i < route.Length; i++)
            {
                DottedLine(camera, route[i - 1], route[i]);
            }
            if (order.Loop && route.Length > 2)
            {
                DottedLine(camera, route[route.Length - 1], route[0]);
            }
            for (int i = 0; i < route.Length; i++)
            {
                if (CursorPicker.ToScreen(camera, route[i], out Vector2 point))
                {
                    GUI.DrawTexture(new Rect(point.x - RoutePointSize / 2f, point.y - RoutePointSize / 2f, RoutePointSize, RoutePointSize), _dot);
                }
            }
        }
        GUI.color = previous;
    }

    private void DrawGrenadeTargets(Camera camera)
    {
        ItemOrders.GrenadeTargets(_grenadeThrowers, _grenadeTargets);
        if (_grenadeTargets.Count == 0)
        {
            return;
        }
        _dot ??= Dot(32);
        Color previous = GUI.color;
        GUI.color = Theme.Danger;
        for (int i = 0; i < _grenadeTargets.Count; i++)
        {
            if (Plugin.OrderLines.Value)
            {
                DottedLine(camera, _grenadeThrowers[i], _grenadeTargets[i]);
            }
            if (CursorPicker.ToScreen(camera, _grenadeTargets[i], out Vector2 target))
            {
                GUI.Label(new Rect(target.x - 20f, target.y - 20f, 40f, 40f), MarkerGrenade, _marker);
            }
        }
        GUI.color = previous;
    }

    private void DottedCircle(Camera camera, Vector3 center, float radius)
    {
        _dot ??= Dot(32);
        int dots = Mathf.Clamp(Mathf.RoundToInt(radius * Mathf.PI * 2f / OrderDotSpacing), CircleMinDots, CircleMaxDots);
        for (int i = 0; i < dots; i++)
        {
            float angle = i * Mathf.PI * 2f / dots;
            Vector3 point = center + new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * radius;
            if (CursorPicker.ToScreen(camera, point, out Vector2 screen))
            {
                GUI.DrawTexture(new Rect(screen.x - OrderDotSize / 2f, screen.y - OrderDotSize / 2f, OrderDotSize, OrderDotSize), _dot);
            }
        }
        if (CursorPicker.ToScreen(camera, center, out Vector2 middle))
        {
            GUI.DrawTexture(new Rect(middle.x - RoutePointSize / 2f, middle.y - RoutePointSize / 2f, RoutePointSize, RoutePointSize), _dot);
        }
    }

    private void DottedLine(Camera camera, Vector3 from, Vector3 to)
    {
        float length = Vector3.Distance(from, to);
        int dots = Mathf.Min(OrderMaxDots, Mathf.FloorToInt(length / OrderDotSpacing));
        for (int i = 1; i < dots; i++)
        {
            if (CursorPicker.ToScreen(camera, Vector3.Lerp(from, to, (float)i / dots), out Vector2 screen))
            {
                GUI.DrawTexture(new Rect(screen.x - OrderDotSize / 2f, screen.y - OrderDotSize / 2f, OrderDotSize, OrderDotSize), _dot);
            }
        }
    }

    // The game lays the strike grid as an axis-aligned square around the point (zone Rotate is set to 0).
    private void DrawStrikeArea(Camera camera, Vector3 center, float side)
    {
        _dot ??= Dot(32);
        float half = side / 2f;
        Color previous = GUI.color;
        GUI.color = StrikeAreaColor;
        for (int edge = 0; edge < 4; edge++)
        {
            for (int i = 0; i < StrikeAreaDotsPerEdge; i++)
            {
                float t = -half + side * i / StrikeAreaDotsPerEdge;
                Vector3 offset = edge switch
                {
                    0 => new Vector3(t, 0f, -half),
                    1 => new Vector3(half, 0f, t),
                    2 => new Vector3(-t, 0f, half),
                    _ => new Vector3(-half, 0f, -t)
                };
                if (CursorPicker.ToScreen(camera, center + offset, out Vector2 screen))
                {
                    GUI.DrawTexture(new Rect(screen.x - 3f, screen.y - 3f, 6f, 6f), _dot);
                }
            }
        }
        if (CursorPicker.ToScreen(camera, center, out Vector2 middle))
        {
            GUI.DrawTexture(new Rect(middle.x - 5f, middle.y - 5f, 10f, 10f), _dot);
        }
        GUI.color = previous;
    }

    private void DrawWedge(Camera camera, CursorPicker picker, List<Color> colors, bool crown)
    {
        Vector3 anchor = picker.Turning ? picker.TurnAnchor : picker.NavPoint;
        Vector3 heading = Formation.Heading(picker.Turning ? picker.TurnYaw : _mode.Camera.Yaw);
        Color previous = GUI.color;
        for (int i = 0; i < colors.Count; i++)
        {
            if (!CursorPicker.ToScreen(camera, anchor + Formation.Wedge(i, _mode.GroupSpacing, heading), out Vector2 screen))
            {
                continue;
            }
            float size = i == 0 ? 16f : 10f;
            GUI.color = new Color(0f, 0f, 0f, 0.6f);
            GUI.DrawTexture(new Rect(screen.x - size / 2f - 2f, screen.y - size / 2f - 2f, size + 4f, size + 4f), DotTexture);
            GUI.color = colors[i];
            GUI.DrawTexture(new Rect(screen.x - size / 2f, screen.y - size / 2f, size, size), DotTexture);
            if (i == 0 && crown)
            {
                GUI.color = previous;
                GUI.Label(new Rect(screen.x - 20f, screen.y - size - 14f, 40f, 20f), MarkupColorOpen + ColorAccent + ">" + GlyphCrown + MarkupColorEnd, _label);
            }
        }
        GUI.color = previous;
    }

    private static Color ColorOf(WildSpawnType role) =>
        Plugin.KindColors.TryGetValue(BotKinds.Classify(role, HostilityRules.SideOf(role)), out var entry) ? entry.Value : Color.white;

    private void BuildStatus(CursorPicker picker)
    {
        StringBuilder b = _builder.Clear();
        b.Append(LabelCursorHeader);
        if (picker.HasGround)
        {
            Vector3 ground = picker.Ground;
            b.Append(Mathf.RoundToInt(ground.x)).Append(", ").Append(Mathf.RoundToInt(ground.y)).Append(", ").Append(Mathf.RoundToInt(ground.z));
            if (!picker.HasNavPoint)
            {
                b.Append(LabelNoNavmesh);
            }
        }
        else
        {
            b.Append('-');
        }

        b.Append(LabelSelectedHeader);
        int count = picker.Selection.Count;
        if (count == 0)
        {
            b.Append('-');
        }
        else if (count == 1)
        {
            AppendDescription(b, picker.Selected);
        }
        else
        {
            b.Append(count).Append(LabelUnitsSuffix);
        }

        Player following = _mode.Camera.Following;
        if (following != null)
        {
            b.Append(LabelCameraLockedOn).Append(following.Profile?.Nickname).Append(LabelLockRelease);
        }
        _statusLeft = b.ToString();

        _statusRight = _spawn.Group != null ? LabelPlacingGroupClick
            : _spawn.Armed ? LabelPlacingClickThe
            : _mode.TeleportArmed ? LabelPlacingTeleport
            : _mode.MoveArmed ? LabelPlacingMove
            : _mode.GrenadeArmed ? LabelPlacingGrenade
            : _mode.DefendArmed ? LabelPlacingDefend
            : _mode.PatrolArmed ? LabelPlacingPatrol
            : _mode.FollowArmed ? LabelPlacingFollow
            : _events.Armed ? LabelPlacingMortar
            : _hint;

        b.Clear();
        if (Singleton<GameWorld>.Instantiated && Singleton<GameWorld>.Instance.GameDateTime != null)
        {
            b.Append(LabelTimeHeader).Append(Theme.Time(Singleton<GameWorld>.Instance.GameDateTime.Calculate())).Append("     ");
        }
        b.Append(LabelUnitsHeader).Append(Commands.AliveCount).Append('/').Append(Commands.MaxUnits);
        if (Commands.Pending > 0)
        {
            b.Append("  " + MarkupColorOpen + ColorAccent + ">+").Append(Commands.Pending).Append(LabelSpawningTail);
        }
        if (WorldPause.Paused)
        {
            b.Append(LabelWorldPaused);
        }
        _topInfo = b.ToString();

        int units = Commands.AliveCount;
        if (units != _listRailCount)
        {
            _listRailCount = units;
            _listRail = string.Format(LabelRailList, units);
        }

        _command.Refresh(_mode);
    }

    private void DrawLabels(Camera camera, CursorPicker picker, GameWorld world)
    {
        if (world != _labelWorld)
        {
            _labelWorld = world;
            _labels.Clear();
        }

        float now = Time.unscaledTime;
        if (now >= _nextLabelPrune)
        {
            _nextLabelPrune = now + LabelPruneInterval;
            PruneLabels();
        }

        float maxSqr = Plugin.LabelDistance.Value * Plugin.LabelDistance.Value;
        Vector3 cameraPosition = camera.transform.position;
        Player hoveredPlayer = picker.Hovered;
        int colorVersion = BotKinds.ColorVersion & 0xFFFF;
        List<Player> players = world.AllAlivePlayersList;

        // Group membership changes after spawning (followers attach once active), so relations are refreshed on a timer too.
        Player subject = picker.Selected;
        if (subject != _relationSubject || Hostility.Version != _relationHostility || now >= _nextRelation)
        {
            _relationSubject = subject;
            _relationHostility = Hostility.Version;
            _nextRelation = now + RelationRefresh;
            _relationVersion++;
        }

        for (int i = 0; i < players.Count; i++)
        {
            Player player = players[i];
            if (player == null || player.IsYourPlayer || player == world.MainPlayer)
            {
                continue;
            }

            Vector3 position = player.Position;
            if ((position - cameraPosition).sqrMagnitude > maxSqr || !CursorPicker.ToScreen(camera, position + Vector3.up * 2.1f, out Vector2 screen))
            {
                continue;
            }
            if (screen.x < -LabelMarginX || screen.x > Screen.width + LabelMarginX || screen.y < -LabelMarginY || screen.y > Screen.height + LabelMarginY)
            {
                continue;
            }

            bool selected = picker.IsSelected(player);
            bool hovered = player == hoveredPlayer;
            bool ordered = Commands.HasOrder(player);
            bool ours = Commands.IsOurs(player);
            int health = selected || hovered ? HealthPercent(player) : 127;

            int key = (selected ? 1 : 0) | (hovered ? 2 : 0) | (ordered ? 4 : 0) | (ours ? 8 : 0) | (health << 4) | (colorVersion << 12);
            if (!_labels.TryGetValue(player, out LabelCache cache))
            {
                cache = new LabelCache();
                _labels[player] = cache;
            }
            if (cache.Key != key)
            {
                cache.Key = key;
                cache.Text = BuildLabel(player, selected, hovered, ordered, ours, health);
                _measure.text = cache.Text;
                cache.Width = _label.CalcSize(_measure).x;
            }
            if (cache.RelationVersion != _relationVersion)
            {
                cache.RelationVersion = _relationVersion;
                cache.Relation = Relation(subject, player);
            }

            GUI.Label(new Rect(screen.x - 150f, screen.y - 22f, 300f, 22f), cache.Text, _label);
            if (cache.Relation != Attitude.Unknown)
            {
                DrawRelation(new Vector2(screen.x - cache.Width / 2f - 9f, screen.y - 9f), AttitudeColors[(int)cache.Relation]);
            }
        }
    }

    // How the unit is set toward the selected one, as in the BOTS list badges. A bot that has already taken the other as
    // an enemy (a neutral USEC that was shot at, a squadmate shot by the bot you control) shows hostile; otherwise bots
    // of one group are allies.
    private static Attitude Relation(Player subject, Player other)
    {
        if (subject == null || other == subject || subject.Profile == null || other.Profile == null)
        {
            return Attitude.Unknown;
        }
        BotOwner subjectBot = subject.AIData?.BotOwner;
        BotOwner otherBot = other.AIData?.BotOwner;
        if (HasEnemy(subjectBot, other) || HasEnemy(otherBot, subject))
        {
            return Attitude.Enemy;
        }
        if (subjectBot?.BotsGroup != null && subjectBot.BotsGroup == otherBot?.BotsGroup)
        {
            return Attitude.Ally;
        }

        bool subjectIsBot = Bots.IsBot(subject);
        bool otherIsBot = Bots.IsBot(other);
        WildSpawnType subjectRole = subject.Profile.Info.Settings.Role;
        WildSpawnType otherRole = other.Profile.Info.Settings.Role;
        if (subjectIsBot && otherIsBot)
        {
            Attitude listed = Hostility.Between(subjectRole, subject.Side, otherRole, other.Side).Kind;
            if (subjectBot?.BotsGroup == null || otherBot?.BotsGroup == null || listed == Attitude.Chance)
            {
                return listed;
            }
            // Faction mods change hostility at runtime, so the group's own check decides; it rolls chances anew on each call.
            if (subjectBot.BotsGroup.IsPlayerEnemy(other) || otherBot.BotsGroup.IsPlayerEnemy(subject))
            {
                return Attitude.Enemy;
            }
            return listed == Attitude.Enemy ? Attitude.Neutral : listed;
        }
        if (subjectIsBot)
        {
            return Hostility.TowardPlayer(subjectRole, other.Side).Kind;
        }
        return otherIsBot ? Hostility.TowardPlayer(otherRole, subject.Side).Kind : Attitude.Unknown;
    }

    private static bool HasEnemy(BotOwner bot, Player other) =>
        bot != null && ((bot.BotsGroup != null && EnemyTables.Lists(bot.BotsGroup.Enemies, other.ProfileId)) || (bot.EnemiesController?.EnemyInfos != null && EnemyTables.Lists(bot.EnemiesController.EnemyInfos, other.ProfileId)));

    private static void DrawRelation(Vector2 center, Color color)
    {
        const float size = 9f;
        Color previous = GUI.color;
        GUI.color = new Color(0f, 0f, 0f, 0.7f);
        GUI.DrawTexture(new Rect(center.x - size / 2f - 1.5f, center.y - size / 2f - 1.5f, size + 3f, size + 3f), DotTexture);
        GUI.color = color;
        GUI.DrawTexture(new Rect(center.x - size / 2f, center.y - size / 2f, size, size), DotTexture);
        GUI.color = previous;
    }

    private static Color[] BuildAttitudeColors()
    {
        Array kinds = Enum.GetValues(typeof(Attitude));
        Color[] colors = new Color[kinds.Length];
        foreach (Attitude kind in kinds)
        {
            colors[(int)kind] = ColorUtility.TryParseHtmlString(HostilityRules.Hex(kind) ?? "", out Color color) ? color : Color.clear;
        }
        return colors;
    }

    private static readonly Color ReturnColor = new(1f, 0.2f, 1f, 1f);
    private static Texture2D _dot;
    private static Texture2D DotTexture => _dot ??= Dot(32);

    private void DrawReturnPoint(Camera camera)
    {
        if (_mode.Controlling || _mode.WatchingDead)
        {
            return;
        }
        bool moving = _mode.ReturnArmed;
        CursorPicker picker = _mode.Picker;
        if (CursorPicker.ToScreen(camera, _mode.ReturnPoint, out Vector2 screen))
        {
            if (picker.IsSelected(_mode.Player))
            {
                DrawSelectedRing(screen);
            }
            DrawDot(screen, moving ? 0.45f : 1f, moving ? null : LabelYouReturnHereMarkup);
        }
        if (moving && picker.HasNavPoint && CursorPicker.ToScreen(camera, picker.NavPoint, out Vector2 preview))
        {
            DrawDot(preview, 1f, LabelReturnHereMarkup);
        }
    }

    private static void DrawSelectedRing(Vector2 screen)
    {
        const float size = 28f;
        Color previous = GUI.color;
        GUI.color = Plugin.SelectionColor.Value;
        GUI.DrawTexture(new Rect(screen.x - size / 2f, screen.y - size / 2f, size, size), DotTexture);
        GUI.color = previous;
    }

    private void DrawDot(Vector2 screen, float alpha, string caption)
    {
        const float size = 18f;
        Color previous = GUI.color;
        GUI.color = new Color(0f, 0f, 0f, 0.6f * alpha);
        GUI.DrawTexture(new Rect(screen.x - size / 2f - 2f, screen.y - size / 2f - 2f, size + 4f, size + 4f), DotTexture);
        GUI.color = new Color(ReturnColor.r, ReturnColor.g, ReturnColor.b, alpha);
        GUI.DrawTexture(new Rect(screen.x - size / 2f, screen.y - size / 2f, size, size), DotTexture);
        GUI.color = previous;
        if (caption != null)
        {
            GUI.Label(new Rect(screen.x - 60f, screen.y + size / 2f + 2f, 120f, 20f), caption, _label);
        }
    }

    private static Texture2D Dot(int size)
    {
        Texture2D texture = new(size, size, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear };
        float radius = size / 2f;
        Color[] pixels = new Color[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float distance = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(radius, radius));
                pixels[y * size + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(radius - distance));
            }
        }
        texture.SetPixels(pixels);
        texture.Apply();
        return texture;
    }

    private string BuildLabel(Player player, bool selected, bool hovered, bool ordered, bool ours, int health)
    {
        StringBuilder b = _builder.Clear();
        bool emphasised = selected || hovered;
        if (emphasised)
        {
            b.Append(MarkupBoldOpen);
        }
        b.Append(MarkupColorOpen).Append(BotKinds.Hex(BotKinds.Classify(player))).Append('>');
        if (selected)
        {
            b.Append(MarkerSelected);
        }
        if (ordered)
        {
            b.Append(MarkerOrdered);
        }
        if (ours)
        {
            b.Append(MarkerOurs);
        }
        AppendDescription(b, player);
        b.Append(MarkupColorEnd);
        if (emphasised)
        {
            b.Append(MarkupBoldEnd);
            if (health <= 100)
            {
                b.Append("  ").Append(Theme.Percent(health));
            }
        }
        return b.ToString();
    }

    private void PruneLabels()
    {
        _labelGone.Clear();
        foreach (KeyValuePair<Player, LabelCache> entry in _labels)
        {
            Player player = entry.Key;
            if (player == null || player.HealthController == null || !player.HealthController.IsAlive)
            {
                _labelGone.Add(player);
            }
        }
        for (int i = 0; i < _labelGone.Count; i++)
        {
            _labels.Remove(_labelGone[i]);
        }
        _labelGone.Clear();
    }

    private static void AppendDescription(StringBuilder b, Player player)
    {
        Profile profile = player.Profile;
        if (profile == null)
        {
            b.Append('?');
            return;
        }

        if (!Bots.IsBot(player))
        {
            b.Append(profile.Nickname).Append(player.IsYourPlayer || player == Singleton<GameWorld>.Instance?.MainPlayer ? LabelYouSuffix : LabelPlayerSuffix);
            return;
        }

        b.Append(SpawnNames.Of(profile.Info.Settings.Role)).Append(SeparatorDot).Append(profile.Nickname);
    }

    internal static int HealthPercent(Player player)
    {
        IHealthController health = player.HealthController;
        if (health == null)
        {
            return 127;
        }

        ValueStruct common = health.GetBodyPartHealth(EBodyPart.Common);
        return common.Maximum > 0f ? Mathf.Clamp(Mathf.RoundToInt(common.Current / common.Maximum * 100f), 0, 100) : 127;
    }

    // Your parked character is under the map; the return dot shows its selection instead.
    private static void DrawSelectionBrackets(Camera camera, CursorPicker picker, PerunMode mode)
    {
        Color tint = Plugin.SelectionColor.Value;
        IReadOnlyList<Player> selection = picker.Selection;
        for (int i = 0; i < selection.Count; i++)
        {
            if (!mode.IsParked(selection[i]))
            {
                DrawBrackets(camera, selection[i], tint, 2f);
            }
        }

        Player hovered = picker.Hovered;
        if (hovered != null && !picker.IsSelected(hovered))
        {
            DrawBrackets(camera, hovered, new Color(1f, 1f, 1f, 0.55f), 1f);
        }
    }

    private static readonly Color LeaderColor = new(1f, 0.78f, 0.28f, 0.9f);
    private readonly HashSet<BotOwner> _leadersShown = new();

    // Each selected follower's leader gets gold brackets and a crown; a selected leader gets the crown himself.
    private void DrawLeaders(Camera camera, CursorPicker picker)
    {
        _leadersShown.Clear();
        IReadOnlyList<Player> selection = picker.Selection;
        for (int i = 0; i < selection.Count; i++)
        {
            BotOwner bot = selection[i]?.AIData?.BotOwner;
            BotOwner leader = Bots.LeaderOf(bot) ?? (Bots.IsLeader(bot) ? bot : null);
            Player body = leader?.GetPlayer;
            if (body == null || !_leadersShown.Add(leader))
            {
                continue;
            }
            if (!picker.IsSelected(body))
            {
                DrawBrackets(camera, body, LeaderColor, 1.5f);
            }
            if (CursorPicker.ToScreen(camera, body.Position + Vector3.up * 2.5f, out Vector2 crown))
            {
                GUI.Label(new Rect(crown.x - 20f, crown.y - 20f, 40f, 40f), GlyphCrown, _marker);
            }
        }
    }

    private readonly HashSet<BotOwner> _linkLeaders = new();
    private static readonly Color LinkColor = new(1f, 1f, 1f, 0.75f);

    // Link view: a thin line from every bot to its leader, a crown on each leader, and the line being dragged.
    private void DrawLinks(Camera camera, CursorPicker picker, GameWorld world)
    {
        _linkLeaders.Clear();
        float maxSqr = Plugin.LabelDistance.Value * Plugin.LabelDistance.Value;
        Vector3 cameraPosition = camera.transform.position;
        List<Player> players = world.AllAlivePlayersList;
        for (int i = 0; i < players.Count; i++)
        {
            Player player = players[i];
            BotOwner bot = player != null ? player.AIData?.BotOwner : null;
            BotOwner leader = Bots.LeaderOf(bot);
            Player body = leader?.GetPlayer;
            if (body == null || player == picker.LinkFrom || (player.Position - cameraPosition).sqrMagnitude > maxSqr)
            {
                continue;
            }
            if (CursorPicker.ToScreen(camera, Chest(player), out Vector2 from) && CursorPicker.ToScreen(camera, Chest(body), out Vector2 to))
            {
                DrawLine(from, to, LinkColor, 1.5f);
            }
            if (_linkLeaders.Add(leader) && CursorPicker.ToScreen(camera, body.Position + Vector3.up * 2.5f, out Vector2 crown))
            {
                GUI.Label(new Rect(crown.x - 20f, crown.y - 20f, 40f, 40f), GlyphCrown, _marker);
            }
        }

        Player dragged = picker.LinkFrom;
        if (dragged != null && CursorPicker.ToScreen(camera, Chest(dragged), out Vector2 start))
        {
            Player over = picker.Hovered;
            Vector2 end = Event.current.mousePosition;
            if (over != null && over != dragged && CursorPicker.ToScreen(camera, Chest(over), out Vector2 target))
            {
                end = target;
            }
            DrawLine(start, end, LeaderColor, 2f);
        }
    }

    private static Vector3 Chest(Player player) => player.Position + Vector3.up * 1.3f;

    private static void DrawLine(Vector2 from, Vector2 to, Color color, float width)
    {
        Vector2 delta = to - from;
        float length = delta.magnitude;
        if (length < 1f)
        {
            return;
        }
        Matrix4x4 matrix = GUI.matrix;
        GUIUtility.RotateAroundPivot(Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg, from);
        Theme.Rect(new Rect(from.x, from.y - width / 2f, length, width), color);
        GUI.matrix = matrix;
    }

    private static void DrawBrackets(Camera camera, Player player, Color color, float thickness)
    {
        if (player == null || player.HealthController == null || !player.HealthController.IsAlive)
        {
            return;
        }

        Vector3 feet = player.Position;
        if (!CursorPicker.ToScreen(camera, feet, out Vector2 bottom) || !CursorPicker.ToScreen(camera, feet + Vector3.up * 1.85f, out Vector2 top))
        {
            return;
        }

        float height = Mathf.Max(bottom.y - top.y, 16f);
        float width = Mathf.Max(height * 0.55f, 12f);
        float centerX = (bottom.x + top.x) * 0.5f;
        Rect rect = new(centerX - width * 0.5f, bottom.y - height, width, height);
        rect = new Rect(rect.x - 4f, rect.y - 4f, rect.width + 8f, rect.height + 8f);
        float arm = Mathf.Clamp(Mathf.Min(rect.width, rect.height) * 0.3f, 5f, 24f);

        Brackets(new Rect(rect.x - 1f, rect.y - 1f, rect.width + 2f, rect.height + 2f), arm + 1f, thickness + 2f, new Color(0f, 0f, 0f, color.a * 0.7f));
        Brackets(rect, arm, thickness, color);
    }

    private static void Brackets(Rect r, float arm, float t, Color color)
    {
        Theme.Rect(new Rect(r.xMin, r.yMin, arm, t), color);
        Theme.Rect(new Rect(r.xMin, r.yMin, t, arm), color);
        Theme.Rect(new Rect(r.xMax - arm, r.yMin, arm, t), color);
        Theme.Rect(new Rect(r.xMax - t, r.yMin, t, arm), color);
        Theme.Rect(new Rect(r.xMin, r.yMax - t, arm, t), color);
        Theme.Rect(new Rect(r.xMin, r.yMax - arm, t, arm), color);
        Theme.Rect(new Rect(r.xMax - arm, r.yMax - t, arm, t), color);
        Theme.Rect(new Rect(r.xMax - t, r.yMax - arm, t, arm), color);
    }

    private static void FrameRect(Rect r, float t, Color color, float outset)
    {
        r = new Rect(r.x - outset, r.y - outset, r.width + outset * 2f, r.height + outset * 2f);
        Theme.Rect(new Rect(r.xMin, r.yMin, r.width, t), color);
        Theme.Rect(new Rect(r.xMin, r.yMax - t, r.width, t), color);
        Theme.Rect(new Rect(r.xMin, r.yMin, t, r.height), color);
        Theme.Rect(new Rect(r.xMax - t, r.yMin, t, r.height), color);
    }

    private void EnsureStyles()
    {
        if (_label != null)
        {
            return;
        }

        _label = new GUIStyle(GUI.skin.label)
        {
            alignment = TextAnchor.LowerCenter,
            richText = true,
            fontSize = 12
        };
        _label.normal.textColor = Color.white;

        _banner = new GUIStyle(GUI.skin.box)
        {
            alignment = TextAnchor.MiddleCenter,
            richText = true,
            fontSize = 14
        };
        _banner.normal.textColor = new Color(1f, 0.85f, 0.2f);

        _label2 = new GUIStyle(GUI.skin.label)
        {
            alignment = TextAnchor.UpperLeft,
            richText = true,
            fontSize = 13,
            fontStyle = FontStyle.Bold
        };
        _label2.normal.textColor = new Color(1f, 0.85f, 0.2f);

        _marker = new GUIStyle(GUI.skin.label)
        {
            alignment = TextAnchor.MiddleCenter,
            fontSize = 26,
            fontStyle = FontStyle.Bold
        };
        _marker.normal.textColor = new Color(1f, 0.85f, 0.2f);
    }
}
