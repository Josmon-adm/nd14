using Content.Shared.ActionBlocker;
using Content.Shared.Administration.Logs;
using Content.Shared.Alert;
using Content.Shared.DoAfter;
using Content.Shared.Interaction;
using Content.Shared.Mobs.Systems;
using Content.Shared.Popups;
using Content.Shared.Rotation;
using Content.Shared.Standing;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;
using Robust.Shared.Timing;
using Content.Shared.Buckle.Components;
using Content.Shared.DragDrop;

namespace Content.Shared.Buckle;

public abstract partial class SharedBuckleSystem : EntitySystem
{
    [Dependency] private IGameTiming _gameTiming = default!;
    [Dependency] private ISharedAdminLogManager _adminLogger = default!;
    [Dependency] private ISharedPlayerManager _playerManager = default!;

    [Dependency] protected ActionBlockerSystem ActionBlocker = default!;
    [Dependency] protected SharedAppearanceSystem Appearance = default!;

    [Dependency] private AlertsSystem _alerts = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedJointSystem _joints = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private StandingStateSystem _standing = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedRotationVisualsSystem _rotationVisuals = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;

// ND start edit
private void OnCargoStrapCanDropTarget(
    EntityUid uid,
    BuckleComponent component,
    ref CanDropTargetEvent args)
{
    if (!HasComp<CargoStrapComponent>(args.Dragged) ||
        !TryComp<StrapComponent>(args.Dragged, out var strap))
        return;

    args.CanDrop =
        StrapCanDragDropOn(
            args.Dragged,
            args.User,
            args.Dragged,
            uid,
            strap,
            component)
        && !_whitelistSystem.IsWhitelistFail(strap.Whitelist, uid)
        && !_whitelistSystem.IsBlacklistPass(strap.Blacklist, uid)
        && StrapHasSpace(args.Dragged, component, strap);

    args.Handled = true;
}

private void OnCargoStrapDragged(
    EntityUid uid,
    CargoStrapComponent component,
    ref DragDropDraggedEvent args)
{
    if (!TryComp<StrapComponent>(uid, out var strap) ||
        !TryComp(args.Target, out BuckleComponent? buckle))
        return;

    // Проверяем дистанцию и возможность взаимодействия.
    if (!StrapCanDragDropOn(
        uid,
        args.User,
        uid,
        args.Target,
        strap,
        buckle))
        return;

    // Проверяем возможность пристегнуть ящик.
    if (!CanBuckle(args.Target, args.User, uid, true, out _, buckle))
        return;

    var delay = strap.BuckleDoafterTime;

    if (buckle.BuckleDelay != null)
        delay = buckle.BuckleDelay.Value;

    var doAfterArgs = new DoAfterArgs(
        EntityManager,
        args.User,
        delay,
        new BuckleDoAfterEvent(),
        args.Target,
        args.Target,
        uid)
    {
        BreakOnMove = true,
        BreakOnDamage = true,
        AttemptFrequency = AttemptFrequency.EveryTick
    };

    _doAfter.TryStartDoAfter(doAfterArgs);

    // Не даём DragDropSystem обрабатывать drop повторно.
    args.Handled = true;
}
// ND end edit

    /// <inheritdoc/>
    public override void Initialize()
    {
        base.Initialize();

        UpdatesAfter.Add(typeof(SharedInteractionSystem));
        UpdatesAfter.Add(typeof(SharedInputSystem));

        InitializeBuckle();
        InitializeStrap();
        InitializeInteraction();
    }
}
