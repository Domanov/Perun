using System.Text;
using DrakiaXYZ.BigBrain.Brains;
using EFT;
using UnityEngine;
using static Perun.Client.Orders.Constants.PerunItemLayer;

namespace Perun.Client.Orders;

// Above the move order: a heal or throw runs to its end, then the move order (if any) picks up again.
public class PerunItemLayer : CustomLayer
{
    public const int LayerPriority = PerunOrderLayer.LayerPriority + 1;

    public PerunItemLayer(BotOwner botOwner, int priority) : base(botOwner, priority)
    {
    }

    public override string GetName() => BrainLayerItem;

    public override bool IsActive() => ItemOrders.TryGet(BotOwner, out _);

    public override Action GetNextAction() => new(typeof(PerunItemLogic), BrainReasonItem);

    public override bool IsCurrentActionEnding() => !ItemOrders.TryGet(BotOwner, out _);

    public override void BuildDebugText(StringBuilder stringBuilder)
    {
        if (ItemOrders.TryGet(BotOwner, out ItemOrder order))
        {
            stringBuilder.AppendLine(string.Format(DumpItem, order.Kind, order.Started));
        }
    }
}

public class PerunItemLogic : CustomLogic
{
    private const float HealTimeout = 60f;
    private const float ThrowTimeout = 8f;
    private const int MaxApplications = 8;

    private readonly SainGate _sain = new();

    public PerunItemLogic(BotOwner botOwner) : base(botOwner)
    {
    }

    public override void Start()
    {
        _sain.Start(BotOwner);
        BotOwner.StopMove();
        BotOwner.Sprint(false);
    }

    public override void Update(CustomLayer.ActionData data)
    {
        if (!ItemOrders.TryGet(BotOwner, out ItemOrder order) || _sain.Settling())
        {
            return;
        }

        if (order.Kind == ItemOrderKind.Heal)
        {
            UpdateHeal(order);
        }
        else
        {
            UpdateThrow(order);
        }
    }

    private void UpdateHeal(ItemOrder order)
    {
        BotMedecine medecine = BotOwner.Medecine;
        if (medecine.Using)
        {
            order.Started = true;
            return;
        }
        if (Time.time - order.IssuedAt > HealTimeout || order.Applied >= MaxApplications)
        {
            ItemOrders.Finish(BotOwner);
            return;
        }
        if (BotOwner.WeaponManager.Reload.Reloading || BotOwner.WeaponManager.Selector.IsChanging)
        {
            return;
        }

        // The game's own heal check also waits out HEAL_DELAY_SEC between items; an order skips that wait.
        BotFirstAid firstAid = medecine.FirstAid;
        firstAid.FindDamagedPart();
        if (firstAid.Damaged && firstAid.HaveSmth2Use)
        {
            firstAid.TryApplyToCurrentPart(null, null);
            if (medecine.Using)
            {
                order.Applied++;
                return;
            }
        }

        BotSurgicalKit surgicalKit = medecine.SurgicalKit;
        if (surgicalKit.ShallStartUse())
        {
            surgicalKit.ApplyToCurrentPart(null);
            if (medecine.Using)
            {
                order.Applied++;
                return;
            }
        }

        ItemOrders.Finish(BotOwner);
    }

    // DoThrow is called every frame, as the game's own throw node does: it keeps the bot turned to the throw direction
    // until the grenade leaves the hand.
    private void UpdateThrow(ItemOrder order)
    {
        BotGrenadeController grenades = BotOwner.WeaponManager.Grenades;
        AIGreanageThrowData data = grenades.AIGreanageThrowData;
        if (data == null || data.ThrowComplete || (order.Started && !grenades.ThrowindNow))
        {
            ItemOrders.Finish(BotOwner);
            return;
        }
        if (Time.time - order.IssuedAt > ThrowTimeout)
        {
            if (grenades.ThrowindNow)
            {
                grenades.EndAll(null);
            }
            else
            {
                // Left set, the game's own grenade logic would throw it at this point later.
                grenades.AIGreanageThrowData = null;
            }
            ItemOrders.Finish(BotOwner);
            return;
        }

        grenades.DoThrow();
        if (grenades.ThrowindNow)
        {
            order.Started = true;
        }
    }
}
