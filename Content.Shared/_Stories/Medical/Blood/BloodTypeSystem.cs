using Content.Shared._RMC14.Medical.Stasis;
using Content.Shared._Stories.Medical.BodyZones;
using Content.Shared._Stories.Medical.Organs;
using Content.Shared.Body.Components;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.FixedPoint;
using Content.Shared.Mobs.Systems;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Shared._Stories.Medical.Blood;

public sealed partial class BloodTypeSystem : EntitySystem
{
    private const float DefaultBloodMaxVolume = 560f;
    private static readonly ProtoId<DamageTypePrototype> AsphyxiationType = "Asphyxiation";
    private static readonly TimeSpan ProcessInterval = TimeSpan.FromSeconds(2);

    [Dependency] private SharedBloodstreamSystem _bloodstream = default!;
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private OrganDamageSystem _organs = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private IGameTiming _timing = default!;

    private TimeSpan _nextProcessTime;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<BloodTypeComponent, ComponentInit>(OnInit);
    }

    private void OnInit(Entity<BloodTypeComponent> ent, ref ComponentInit args)
    {
        if (!_net.IsServer || !ent.Comp.RandomizeOnInit)
            return;

        ent.Comp.BloodType = RollBloodType();
        ent.Comp.RandomizeOnInit = false;
        Dirty(ent);
    }

    private BloodTypeKind RollBloodType()
    {
        var roll = _random.Next(100);
        return roll switch
        {
            < 36 => BloodTypeKind.OPlus,
            < 43 => BloodTypeKind.OMinus,
            < 77 => BloodTypeKind.APlus,
            < 83 => BloodTypeKind.AMinus,
            < 92 => BloodTypeKind.BPlus,
            < 94 => BloodTypeKind.BMinus,
            < 98 => BloodTypeKind.ABPlus,
            _ => BloodTypeKind.ABMinus,
        };
    }

    public bool IsCompatible(BloodTypeKind donor, BloodTypeKind recipient)
    {
        return donor switch
        {
            BloodTypeKind.OMinus => true,
            BloodTypeKind.OPlus => recipient is BloodTypeKind.OPlus or BloodTypeKind.APlus or BloodTypeKind.BPlus or BloodTypeKind.ABPlus,
            BloodTypeKind.AMinus => recipient is BloodTypeKind.AMinus or BloodTypeKind.APlus or BloodTypeKind.ABMinus or BloodTypeKind.ABPlus,
            BloodTypeKind.APlus => recipient is BloodTypeKind.APlus or BloodTypeKind.ABPlus,
            BloodTypeKind.BMinus => recipient is BloodTypeKind.BMinus or BloodTypeKind.BPlus or BloodTypeKind.ABMinus or BloodTypeKind.ABPlus,
            BloodTypeKind.BPlus => recipient is BloodTypeKind.BPlus or BloodTypeKind.ABPlus,
            BloodTypeKind.ABMinus => recipient is BloodTypeKind.ABMinus or BloodTypeKind.ABPlus,
            BloodTypeKind.ABPlus => recipient == BloodTypeKind.ABPlus,
            _ => false,
        };
    }

    public string FormatBloodType(BloodTypeKind kind)
    {
        return kind switch
        {
            BloodTypeKind.OMinus => "O-",
            BloodTypeKind.OPlus => "O+",
            BloodTypeKind.AMinus => "A-",
            BloodTypeKind.APlus => "A+",
            BloodTypeKind.BMinus => "B-",
            BloodTypeKind.BPlus => "B+",
            BloodTypeKind.ABMinus => "AB-",
            BloodTypeKind.ABPlus => "AB+",
            _ => "O+",
        };
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (!_net.IsServer)
            return;

        var curTime = _timing.CurTime;
        if (curTime < _nextProcessTime)
            return;

        _nextProcessTime = curTime + ProcessInterval;

        var query = EntityQueryEnumerator<LocalizedBodyComponent, BloodstreamComponent>();
        while (query.MoveNext(out var mob, out _, out var bloodstream))
        {
            if (_mobState.IsDead(mob) || HasComp<CMInStasisComponent>(mob))
                continue;

            var bloodVol = _bloodstream.GetBloodLevelPercentage((mob, bloodstream)) * DefaultBloodMaxVolume;
            var effectiveBlood = bloodVol * _organs.GetHeartEfficiency(mob);

            var oxy = effectiveBlood switch
            {
                < 122f => 5f,
                < 224f => 2f,
                < 336f => 0.75f,
                < 501f => 0.2f,
                _ => 0f,
            };

            if (oxy <= 0f)
                continue;

            var spec = new DamageSpecifier();
            spec.DamageDict[AsphyxiationType] = FixedPoint2.New(oxy);
            _damageable.TryChangeDamage(mob, spec, ignoreResistances: true, interruptsDoAfters: false);
        }
    }
}
