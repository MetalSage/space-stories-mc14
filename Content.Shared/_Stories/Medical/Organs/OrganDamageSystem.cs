using Content.Shared._RMC14.Armor;
using Content.Shared._RMC14.Marines.Skills;
using Content.Shared._RMC14.Medical.Stasis;
using Content.Shared._Stories.Medical.BodyZones;
using Content.Shared._Stories.Medical.Damage;
using Content.Shared.Body.Components;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Eye.Blinding.Components;
using Content.Shared.Eye.Blinding.Systems;
using Content.Shared.FixedPoint;
using Content.Shared.Mobs.Systems;
using Content.Shared.Popups;
using Content.Shared.Rejuvenate;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Shared._Stories.Medical.Organs;

public sealed partial class OrganDamageSystem : EntitySystem
{
    private static readonly EntProtoId<SkillDefinitionComponent> EnduranceSkill = "RMCSkillEndurance";
    private static readonly ProtoId<DamageTypePrototype> AsphyxiationType = "Asphyxiation";
    private static readonly ProtoId<DamageTypePrototype> PoisonType = "Poison";
    private static readonly TimeSpan ProcessInterval = TimeSpan.FromSeconds(2);

    [Dependency] private CMArmorSystem _armor = default!;
    [Dependency] private BlindableSystem _blindable = default!;
    [Dependency] private SharedBodySystem _body = default!;
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private SkillsSystem _skills = default!;
    [Dependency] private IGameTiming _timing = default!;

    private readonly List<Entity<OrganDamageComponent>> _organBuffer = new();

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<BodyComponent, LimbDamagedEvent>(OnLimbDamaged);
        SubscribeLocalEvent<ActiveOrganDamageComponent, RejuvenateEvent>(OnRejuvenate);
    }

    private void OnRejuvenate(Entity<ActiveOrganDamageComponent> ent, ref RejuvenateEvent args)
    {
        foreach (var (organId, _) in _body.GetBodyOrgans(ent))
        {
            if (!TryComp<OrganDamageComponent>(organId, out var organ))
                continue;

            organ.Damage = 0f;
            Dirty(organId, organ);

            if (organ.Kind == OrganKind.Eyes)
                SyncEyeDamage(ent, organ);
        }

        RemComp<ActiveOrganDamageComponent>(ent);
    }

    private void OnLimbDamaged(Entity<BodyComponent> ent, ref LimbDamagedEvent args)
    {
        if (!_net.IsServer || args.BruteDelta <= FixedPoint2.Zero)
            return;

        if (TryComp<MedicalStatusComponent>(args.Body, out var status) && status.NoPermanentDamage)
            return;

        var limb = args.Limb.Comp;
        var physicalLimbZone = BodyZoneHelper.ToPhysicalZone(limb.Zone);

        _organBuffer.Clear();
        foreach (var (organId, _) in _body.GetBodyOrgans(args.Body))
        {
            if (TryComp<OrganDamageComponent>(organId, out var organ) &&
                BodyZoneHelper.ToPhysicalZone(organ.Zone) == physicalLimbZone)
            {
                _organBuffer.Add((organId, organ));
            }
        }

        if (_organBuffer.Count == 0)
            return;

        var brute = args.BruteDelta.Float();
        _armor.GetZoneArmor(args.Body, limb.Zone, out _, out _, out _, out var internalDmg);
        var endurance = _skills.GetSkill(args.Body, EnduranceSkill);
        var armor = internalDmg + endurance * 5f;
        if (args.Context.Sharp)
            armor *= 0.5f;

        var reduced = Math.Max(0f, brute * (1f - Math.Clamp(armor / 100f, 0f, 0.9f)));
        var chance = Math.Clamp((reduced * (2f / 9f) + limb.Brute.Float() * 0.05f) / 100f, 0f, 1f);

        if (!_random.Prob(chance))
            return;

        var picked = _random.Pick(_organBuffer);
        TakeOrganDamage(args.Body, picked, brute * 0.5f);
    }

    public void TakeOrganDamage(EntityUid mob, Entity<OrganDamageComponent> organ, float amount)
    {
        if (amount <= 0f)
            return;

        organ.Comp.Damage = Math.Clamp(organ.Comp.Damage + amount, 0f, organ.Comp.MaxDamage);
        Dirty(organ);

        if (organ.Comp.Status > OrganStatus.Healthy)
            EnsureComp<ActiveOrganDamageComponent>(mob);

        if (organ.Comp.Kind == OrganKind.Eyes)
            SyncEyeDamage(mob, organ.Comp);
    }

    public void RepairOrgan(EntityUid mob, Entity<OrganDamageComponent> organ, float amount)
    {
        if (amount <= 0f)
            return;

        organ.Comp.Damage = Math.Max(0f, organ.Comp.Damage - amount);
        Dirty(organ);

        if (organ.Comp.Kind == OrganKind.Eyes)
            SyncEyeDamage(mob, organ.Comp);

        UpdateActiveState(mob);
    }

    public float GetHeartEfficiency(EntityUid mob)
    {
        foreach (var (organId, _) in _body.GetBodyOrgans(mob))
        {
            if (!TryComp<OrganDamageComponent>(organId, out var organ) || organ.Kind != OrganKind.Heart)
                continue;

            return organ.Status switch
            {
                OrganStatus.Healthy => 1f,
                OrganStatus.Bruised => 0.6f,
                OrganStatus.Broken => 0.2f,
                _ => 1f,
            };
        }

        return 0.2f;
    }

    private void SyncEyeDamage(EntityUid mob, OrganDamageComponent eyes)
    {
        if (!TryComp<BlindableComponent>(mob, out var blindable))
            return;

        var target = eyes.Status switch
        {
            OrganStatus.Broken => blindable.MaxDamage,
            OrganStatus.Bruised => Math.Max(1, blindable.MaxDamage / 2),
            _ => 0,
        };

        var delta = target - blindable.EyeDamage;
        if (delta != 0)
            _blindable.AdjustEyeDamage((mob, blindable), delta);
    }

    private void UpdateActiveState(EntityUid mob)
    {
        foreach (var (organId, _) in _body.GetBodyOrgans(mob))
        {
            if (TryComp<OrganDamageComponent>(organId, out var organ) && organ.Status > OrganStatus.Healthy)
                return;
        }

        RemComp<ActiveOrganDamageComponent>(mob);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (!_net.IsServer)
            return;

        var curTime = _timing.CurTime;
        var query = EntityQueryEnumerator<ActiveOrganDamageComponent>();
        while (query.MoveNext(out var mob, out var active))
        {
            if (curTime < active.NextProcessTime)
                continue;

            active.NextProcessTime = curTime + ProcessInterval;
            Dirty(mob, active);

            if (_mobState.IsDead(mob) || HasComp<CMInStasisComponent>(mob))
                continue;

            if (TryComp<MedicalStatusComponent>(mob, out var status) &&
                status.HasChemEffect(ChemEffectFlags.Peridaxon))
            {
                continue;
            }

            ProcessMobOrgans(mob);
        }
    }

    private void ProcessMobOrgans(EntityUid mob)
    {
        var oxy = 0f;
        var poison = 0f;
        var hasDamaged = false;

        foreach (var (organId, _) in _body.GetBodyOrgans(mob))
        {
            if (!TryComp<OrganDamageComponent>(organId, out var organ))
                continue;

            var status = organ.Status;
            if (status == OrganStatus.Healthy)
                continue;

            hasDamaged = true;

            switch (organ.Kind)
            {
                case OrganKind.Heart:
                    if (status >= OrganStatus.Bruised)
                        oxy += status >= OrganStatus.Broken ? 4f : 1.5f;
                    break;
                case OrganKind.Lungs:
                    if (status >= OrganStatus.Broken)
                        oxy += 3f;
                    else if (status >= OrganStatus.Bruised)
                        oxy += 1f;
                    break;
                case OrganKind.Liver:
                    if (status >= OrganStatus.Broken)
                        poison += 1.5f;
                    else if (status >= OrganStatus.Bruised)
                        poison += 0.5f;
                    break;
                case OrganKind.Kidneys:
                    if (status >= OrganStatus.Broken)
                        poison += 1.5f;
                    else if (status >= OrganStatus.Bruised)
                        poison += 0.5f;
                    break;
                case OrganKind.Brain:
                    if (status >= OrganStatus.Broken)
                    {
                        oxy += 1f;
                        if (_random.Prob(0.25f))
                            _popup.PopupEntity(Loc.GetString("st-organ-brain-throb"), mob, mob, PopupType.MediumCaution);
                    }
                    break;
            }
        }

        if (!hasDamaged)
        {
            RemComp<ActiveOrganDamageComponent>(mob);
            return;
        }

        if (oxy > 0f || poison > 0f)
        {
            var spec = new DamageSpecifier();
            if (oxy > 0f)
                spec.DamageDict[AsphyxiationType] = FixedPoint2.New(oxy);
            if (poison > 0f)
                spec.DamageDict[PoisonType] = FixedPoint2.New(poison);

            _damageable.TryChangeDamage(mob, spec, ignoreResistances: true, interruptsDoAfters: false);
        }
    }
}
