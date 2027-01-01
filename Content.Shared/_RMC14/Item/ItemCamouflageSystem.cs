using Content.Shared._RMC14.Survivor;
using Content.Shared.GameTicking;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Item;
using Content.Shared.Roles;
using Content.Shared.Station;
using Content.Shared.Verbs;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;

namespace Content.Shared._RMC14.Item;

public sealed partial class ItemCamouflageSystem : EntitySystem
{
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private SharedItemSystem _item = default!;
    [Dependency] private MetaDataSystem _metaData = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private SharedStationSpawningSystem _stationSpawning = default!;

    [ViewVariables(VVAccess.ReadWrite)]
    public CamouflageType CurrentMapCamouflage { get; set; } = CamouflageType.Jungle;

    private readonly Queue<Entity<ItemCamouflageComponent>> _items = new();

    public override void Initialize()
    {
        SubscribeLocalEvent<PlayerSpawnCompleteEvent>(OnPlayerSpawnComplete, after: [typeof(SurvivorSystem)]);
        SubscribeLocalEvent<ItemCamouflageComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<ItemCamouflageComponent, GetVerbsEvent<EquipmentVerb>>(OnCamouflageGetEquipmentVerbs);
    }

    private void OnPlayerSpawnComplete(PlayerSpawnCompleteEvent ev)
    {
        if (ev.JobId == null)
            return;

        var mob = ev.Mob;

        if (!_prototypes.TryIndex<JobPrototype>(ev.JobId, out var jobPrototype))
            return;

        if (jobPrototype.CamouflageStartingGear == null)
            return;

        if (!jobPrototype.CamouflageStartingGear.TryGetValue(CurrentMapCamouflage, out var startingGear))
            return;

        _prototypes.TryIndex(startingGear, out var gearProto);
        EquipMapCamoGear(mob, gearProto);
    }

    private void EquipMapCamoGear(EntityUid mob, IEquipmentLoadout? startingGear)
    {
        if (startingGear == null)
            return;

        // Delete any existing gear.
        var slots = _inventory.GetSlotEnumerator(mob, SlotFlags.All);
        while (slots.NextItem(out var item, out var slot))
        {
            var equipmentStr = startingGear.GetGear(slot.Name);
            if (!string.IsNullOrEmpty(equipmentStr))
            {
                _inventory.TryUnequip(mob, slot.Name, silent: true, force: true, checkDoafter: false);
                QueueDel(item);
            }
        }

        _stationSpawning.EquipStartingGear(mob, startingGear);
    }

    private void OnMapInit(Entity<ItemCamouflageComponent> ent, ref MapInitEvent args)
    {
        if (_net.IsClient)
            return;

        _items.Enqueue(ent);
    }

    private void OnCamouflageGetEquipmentVerbs(
        Entity<ItemCamouflageComponent> ent,
        ref GetVerbsEvent<EquipmentVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract)
            return;

        if (!HasCamouflageApplicator(args.User))
            return;

        if (ent.Comp.CamouflageVariations is not { Count: > 0 } variations)
            return;

        // Do not capture the ref event argument in the verb callback.
        var user = args.User;
        var target = ent.Owner;

        // Use the enum order so the menu is consistent between items.
        foreach (var camouflage in Enum.GetValues<CamouflageType>())
        {
            if (!variations.ContainsKey(camouflage))
                continue;

            var selectedCamouflage = camouflage;
            var camouflageName = selectedCamouflage.ToString();

            if (ent.Comp.CamoNames != null &&
                ent.Comp.CamoNames.TryGetValue(selectedCamouflage, out var camoName))
            {
                camouflageName = camoName;
            }

            // A short punctuation prefix groups camouflage choices at the top
            // of the context menu without taking up space with a long category name.
            // Keep the selected marker at the end so selecting a camouflage never
            // changes the verb's sort position.
            var text = $"• {camouflageName}";

            if (selectedCamouflage == ent.Comp.CurrentCamouflage)
                text += " ✓";

            args.Verbs.Add(new EquipmentVerb
            {
                Text = text,
                Act = () => TryApplyCamouflageFromVerb(target, user, selectedCamouflage),
            });
        }
    }

    private bool HasCamouflageApplicator(EntityUid user)
    {
        foreach (var held in _hands.EnumerateHeld(user))
        {
            if (HasComp<CamouflageApplicatorComponent>(held))
                return true;
        }

        return false;
    }

    private void TryApplyCamouflageFromVerb(
        EntityUid target,
        EntityUid user,
        CamouflageType camouflage)
    {
        if (TerminatingOrDeleted(target) || TerminatingOrDeleted(user))
            return;

        // Re-check that the tool is still in the user's hand when the action is selected.
        if (!HasCamouflageApplicator(user))
            return;

        if (!TryComp<ItemCamouflageComponent>(target, out var camouflageComp))
            return;

        if (camouflageComp.CamouflageVariations is not { } variations ||
            !variations.ContainsKey(camouflage))
        {
            return;
        }

        ApplyCamouflage(target, camouflageComp, camouflage);
    }

    private CamouflageType GetInitialCamouflage(ItemCamouflageComponent comp)
    {
        if (comp.CamouflageVariations is not { Count: > 0 } variations ||
            variations.ContainsKey(CurrentMapCamouflage))
        {
            return CurrentMapCamouflage;
        }

        foreach (var camouflage in Enum.GetValues<CamouflageType>())
        {
            if (variations.ContainsKey(camouflage))
                return camouflage;
        }

        return CurrentMapCamouflage;
    }

    private void ApplyCamouflage(
        EntityUid uid,
        ItemCamouflageComponent comp,
        CamouflageType camouflage)
    {
        if (comp.CamouflageVariations is { Count: > 0 } variations &&
            !variations.ContainsKey(camouflage))
        {
            return;
        }

        comp.CurrentCamouflage = camouflage;
        Dirty(uid, comp);

        _appearance.SetData(uid, ItemCamouflageVisuals.Camo, camouflage);

        if (comp.CamoNames != null &&
            comp.CamoNames.TryGetValue(camouflage, out var camoName))
        {
            _metaData.SetEntityName(uid, camoName);
        }

        if (comp.CamoDescriptions != null &&
            comp.CamoDescriptions.TryGetValue(camouflage, out var camoDescription))
        {
            _metaData.SetEntityDescription(uid, camoDescription);
        }

        if (comp.States != null &&
            comp.States.TryGetValue(camouflage, out var camoState))
        {
            _item.SetHeldPrefix(uid, camoState);
        }
    }

    public override void Update(float frameTime)
    {
        if (_items.Count == 0)
            return;

        while (_items.TryDequeue(out var ent))
        {
            if (TerminatingOrDeleted(ent))
                continue;

            var camouflage = GetInitialCamouflage(ent.Comp);
            ApplyCamouflage(ent.Owner, ent.Comp, camouflage);
        }
    }
}
