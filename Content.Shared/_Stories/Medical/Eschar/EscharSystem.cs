using Content.Shared._Stories.Medical.BodyZones;
using Content.Shared._Stories.Medical.Damage;
using Content.Shared.Damage;
using Content.Shared.FixedPoint;
using Content.Shared.Popups;
using Robust.Shared.Network;

namespace Content.Shared._Stories.Medical.Eschar;

public sealed partial class EscharSystem : EntitySystem
{
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedPopupSystem _popup = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<DamageableComponent, LimbDamagedEvent>(OnLimbDamaged);
    }

    private void OnLimbDamaged(Entity<DamageableComponent> ent, ref LimbDamagedEvent args)
    {
        if (!_net.IsServer || args.BurnDelta <= FixedPoint2.Zero)
            return;

        var limb = args.Limb.Comp;
        if (limb.Status.HasFlag(LimbStatusFlags.Destroyed) ||
            limb.Status.HasFlag(LimbStatusFlags.Amputated))
        {
            return;
        }

        if (TryComp<MedicalStatusComponent>(args.Body, out var status) && status.NoPermanentDamage)
            return;

        if (limb.Burn <= limb.MinEscharDamage)
            return;

        if (limb.Status.HasFlag(LimbStatusFlags.Robot))
        {
            if (!limb.Status.HasFlag(LimbStatusFlags.UncalibratedProsthetic))
            {
                limb.Status |= LimbStatusFlags.UncalibratedProsthetic;
                Dirty(args.Limb);
            }
            return;
        }

        if (!limb.Status.HasFlag(LimbStatusFlags.ThirdDegreeBurns))
        {
            limb.Status |= LimbStatusFlags.ThirdDegreeBurns | LimbStatusFlags.Eschar;
            Dirty(args.Limb);
            _popup.PopupEntity(Loc.GetString("st-eschar-formed"), args.Body, PopupType.MediumCaution);
        }
    }

    public void ClearEschar(Entity<LimbDamageComponent> limb)
    {
        limb.Comp.Status &= ~LimbStatusFlags.Eschar;
        Dirty(limb);
    }

    public void ClearThirdDegreeBurns(Entity<LimbDamageComponent> limb)
    {
        limb.Comp.Status &= ~(LimbStatusFlags.ThirdDegreeBurns | LimbStatusFlags.Eschar);
        Dirty(limb);
    }
}
