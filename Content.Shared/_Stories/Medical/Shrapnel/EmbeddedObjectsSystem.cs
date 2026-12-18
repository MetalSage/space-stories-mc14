using Content.Shared._Stories.Medical.Bleeding;
using Content.Shared._Stories.Medical.BodyZones;
using Content.Shared._Stories.Medical.Damage;
using Content.Shared.FixedPoint;
using Content.Shared.Popups;
using Content.Shared.Verbs;
using Robust.Shared.Containers;
using Robust.Shared.Network;
using Robust.Shared.Random;

namespace Content.Shared._Stories.Medical.Shrapnel;

public sealed partial class EmbeddedObjectsSystem : EntitySystem
{
    private const string EmbeddedContainerId = "st_embedded";

    [Dependency] private BleedingSystem _bleeding = default!;
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private LocalizedBodySystem _localizedBody = default!;
    [Dependency] private LocalizedDamageSystem _localizedDamage = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private readonly List<Entity<LimbDamageComponent>> _limbBuffer = new();

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<LocalizedBodyComponent, GetVerbsEvent<AlternativeVerb>>(OnGetVerbs);
    }

    public bool EmbedItem(EntityUid body, Entity<LimbDamageComponent> limb, EntityUid item)
    {
        if (!_net.IsServer)
            return false;

        var container = _container.EnsureContainer<Container>(limb, EmbeddedContainerId);
        if (!_container.Insert(item, container))
            return false;

        var comp = EnsureComp<EmbeddedObjectsComponent>(limb);
        if (!comp.Items.Contains(item))
            comp.Items.Add(item);
        Dirty(limb.Owner, comp);

        _popup.PopupEntity(Loc.GetString("st-shrapnel-embedded"), body, PopupType.MediumCaution);
        return true;
    }

    public bool TryYankEmbedded(EntityUid body, Entity<LimbDamageComponent> limb, EntityUid user, EntityUid item)
    {
        if (!_net.IsServer)
            return false;

        if (!RemoveInternal(limb, item, body))
            return false;

        _localizedDamage.ApplyLimbDamage(body, limb, 10, FixedPoint2.Zero);

        if (_random.Prob(0.20f))
            _bleeding.AddInternalBleeding(body, limb, 30f);

        _popup.PopupEntity(Loc.GetString("st-shrapnel-yanked"), body, user, PopupType.MediumCaution);
        return true;
    }

    public bool RemoveEmbeddedClean(Entity<LimbDamageComponent> limb, EntityUid item, EntityUid dropTarget)
    {
        if (!_net.IsServer)
            return false;

        return RemoveInternal(limb, item, dropTarget);
    }

    private bool RemoveInternal(Entity<LimbDamageComponent> limb, EntityUid item, EntityUid dropTarget)
    {
        if (!TryComp<EmbeddedObjectsComponent>(limb, out var comp) || !comp.Items.Contains(item))
            return false;

        if (_container.TryGetContainer(limb, EmbeddedContainerId, out var container))
            _container.Remove(item, container, force: true);

        comp.Items.Remove(item);
        if (comp.Items.Count == 0)
            RemComp<EmbeddedObjectsComponent>(limb);
        else
            Dirty(limb.Owner, comp);

        _transform.SetCoordinates(item, Transform(dropTarget).Coordinates);
        return true;
    }

    private void OnGetVerbs(Entity<LocalizedBodyComponent> ent, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract)
            return;

        _limbBuffer.Clear();
        _localizedBody.GetLimbs(ent.Owner, _limbBuffer);

        Entity<LimbDamageComponent>? targetLimb = null;
        EntityUid? firstItem = null;

        foreach (var limb in _limbBuffer)
        {
            if (TryComp<EmbeddedObjectsComponent>(limb, out var embedded) && embedded.Items.Count > 0)
            {
                targetLimb = limb;
                firstItem = embedded.Items[0];
                break;
            }
        }

        if (targetLimb == null || firstItem == null)
            return;

        var limbRef = targetLimb.Value;
        var itemRef = firstItem.Value;
        var user = args.User;

        args.Verbs.Add(new AlternativeVerb
        {
            Text = Loc.GetString("st-shrapnel-yank-verb"),
            Act = () => TryYankEmbedded(ent.Owner, limbRef, user, itemRef),
        });
    }
}
