using EFT;
using Perun.Client.Compat;
using UnityEngine;

namespace Perun.Client.Orders;

// Keeps SAIN out of a bot while one of Perun's order layers drives it; see SainCompat.YieldLayers.
internal sealed class SainGate
{
    private const float CheckInterval = 1f;
    private const float Settle = 0.3f;

    private object _component;
    private float _checkAt;
    private float _settleUntil;

    public void Start(BotOwner bot)
    {
        _component = SainCompat.ComponentOf(bot);
        _checkAt = 0f;
        _settleUntil = 0f;
    }

    // True while SAIN is letting go: it stops the mover once on its next update, so a path asked for now would be lost.
    public bool Settling()
    {
        if (_component == null)
        {
            return false;
        }

        float now = Time.time;
        if (now >= _checkAt)
        {
            _checkAt = now + CheckInterval;
            if (SainCompat.YieldLayers(_component))
            {
                _settleUntil = now + Settle;
            }
        }
        return now < _settleUntil;
    }
}
