using Perun.Client.Units;
using Perun.Client.World;
using UnityEngine;
using static Perun.Client.UI.Constants.EventsPanel;

namespace Perun.Client.UI;

internal sealed class EventsPanel
{
    private const float AvailabilityInterval = 1f;

    private bool _armed;
    private bool _pendingToggle;
    private float _area = 60f;
    private int _rounds = 3;
    private int _shells = 5;
    private float _delay = 5f;
    private bool _available;
    private float _availableCheckedAt = -1f;
    private string _areaText;
    private string _roundsText;
    private string _shellsText;
    private string _delayText;

    public bool Visible { get; set; }

    public bool Armed => Visible && _armed && _available;

    public float Area => _area;

    public MortarSettings Settings => new(_area, _rounds, _shells, _delay);

    public void Disarm() => _armed = false;

    public void DrawContent()
    {
        if (Event.current.type == EventType.Layout)
        {
            if (_pendingToggle)
            {
                _pendingToggle = false;
                _armed = !_armed;
            }
            if (Time.unscaledTime >= _availableCheckedAt + AvailabilityInterval)
            {
                _availableCheckedAt = Time.unscaledTime;
                _available = !Commands.IsRemote && MortarStrike.Available;
            }
            if (!_available)
            {
                _armed = false;
            }
        }

        GUILayout.Label(LabelMortarStrike, Theme.Header);
        GUI.enabled = _available;
        if (GUILayout.Toggle(_armed, _armed ? ChipMortarArmed : ChipMortar, Theme.Tab) != _armed)
        {
            _pendingToggle = true;
        }
        GUI.enabled = true;
        if (!_available)
        {
            GUILayout.Label(Commands.IsRemote ? LabelMortarHostOnly : LabelMortarNoMap, Theme.Small);
        }

        GUILayout.Space(6f);
        _area = Mathf.Round(Slider(LabelArea, _area, MortarStrike.MinArea, MortarStrike.MaxArea, ref _areaText, FormatMeters) / 5f) * 5f;
        _rounds = Mathf.RoundToInt(Slider(LabelRounds, _rounds, 1f, MortarStrike.MaxRounds, ref _roundsText, FormatCount));
        _shells = Mathf.RoundToInt(Slider(LabelShells, _shells, 1f, MortarStrike.MaxShellsPerRound, ref _shellsText, FormatCount));
        _delay = Mathf.Round(Slider(LabelDelay, _delay, 0f, MortarStrike.MaxDelay, ref _delayText, FormatSeconds));
    }

    private static float Slider(string label, float value, float min, float max, ref string shown, string format)
    {
        shown ??= string.Format(format, value);
        GUILayout.BeginHorizontal();
        GUILayout.Label(label, Theme.Label, GUILayout.Width(110f));
        float result = GUILayout.HorizontalSlider(value, min, max);
        GUILayout.Label(shown, Theme.Label, GUILayout.Width(52f));
        GUILayout.EndHorizontal();
        if (!Mathf.Approximately(result, value))
        {
            shown = null;
        }
        return result;
    }
}
