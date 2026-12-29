using System.Numerics;
using Content.Shared._RMC14.Barricade.Components;
using Content.Shared._RMC14.Damage.ObstacleSlamming;
using Content.Shared._RMC14.Entrenching;
using Content.Shared._RMC14.Movement;
using Content.Shared._RMC14.Deferred;
using Content.Shared._RMC14.Pulling;
using Content.Shared._RMC14.Stun;
using Content.Shared._RMC14.Weapons.Melee;
using Content.Shared._RMC14.Xenonids.Leap;
using Content.Shared.IdentityManagement;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Pulling.Events;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.Physics;
using Content.Shared.Popups;
using Content.Shared.StatusEffect;
using Content.Shared.Stunnable;
using Content.Shared.Throwing;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Melee.Events;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Map;
using Robust.Shared.Network;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;

namespace Content.Shared._RMC14.Xenonids.Lunge;

public sealed partial class XenoLungeSystem : EntitySystem
{
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private RMCDeferredPhysicsSystem _deferredPhysics = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private ThrowingSystem _throwing = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private PullingSystem _pulling = default!;
    [Dependency] private StatusEffectsSystem _statusEffects = default!;
    [Dependency] private SharedStunSystem _stun = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private XenoSystem _xeno = default!;
    [Dependency] private RMCPullingSystem _rmcPulling = default!;
    [Dependency] private SharedRMCLagCompensationSystem _rmcLagCompensation = default!;
    [Dependency] private RMCObstacleSlammingSystem _rmcObstacleSlamming = default!;
    [Dependency] private RMCSizeStunSystem _size = default!;

    private EntityQuery<PhysicsComponent> _physicsQuery;

    public override void Initialize()
    {
        _physicsQuery = GetEntityQuery<PhysicsComponent>();

        SubscribeAllEvent<XenoLungePredictedHitEvent>(OnPredictedHit);

        SubscribeLocalEvent<XenoLungeComponent, XenoLungeActionEvent>(OnXenoLungeAction);
        SubscribeLocalEvent<XenoLungeComponent, MeleeAttackAttemptEvent>(OnAttackAttempt);

        SubscribeLocalEvent<XenoActiveLungeComponent, ThrowDoHitEvent>(OnXenoLungeHit);
        SubscribeLocalEvent<XenoActiveLungeComponent, LandEvent>(OnXenoLungeLand);

        SubscribeLocalEvent<RMCLungeProtectionComponent, XenoLungeHitAttempt>(OnXenoLungeHitAttempt);

        SubscribeLocalEvent<XenoLungeStunnedComponent, PullStoppedMessage>(OnXenoLungeStunnedPullStopped);

        SubscribeLocalEvent<XenoLungeBarbedKnockbackEvent>(XenoLungeBarbedKnockbackEvent);

        // ND edit: Removed PreventCollideEvent subscription.
    }

    private void OnPredictedHit(XenoLungePredictedHitEvent msg, EntitySessionEventArgs args)
    {
        if (_net.IsClient)
            return;

        if (args.SenderSession.AttachedEntity is not { } ent)
            return;

        if (!TryComp(ent, out XenoActiveLungeComponent? lunging))
            return;

        if (GetEntity(msg.Target) is not { Valid: true } target)
            return;

        if (!lunging.Running)
            return;

        if (lunging.Target != target)
            return;

        _rmcLagCompensation.SetLastRealTick(args.SenderSession.UserId, msg.LastRealTick);
        ApplyLungeHitEffects((ent, lunging), target, true, false);
    }

    private void OnXenoLungeAction(Entity<XenoLungeComponent> xeno, ref XenoLungeActionEvent args)
    {
        if (args.Entity is not { } target)
            return;

        if (!_xeno.CanAbilityAttackTarget(xeno, target))
            return;

        if (args.Handled)
            return;

        var attempt = new XenoLungeAttemptEvent();
        RaiseLocalEvent(xeno, ref attempt);

        if (attempt.Cancelled)
            return;

        args.Handled = true;

        _rmcPulling.TryStopAllPullsFromAndOn(xeno);

        var origin = _transform.GetMapCoordinates(xeno);
        var targetCoords = _rmcLagCompensation.GetCoordinates(target, xeno);
        var targetMapCoordinates = _transform.ToMapCoordinates(targetCoords);

        var diff = targetMapCoordinates.Position - origin.Position;
        var targetDistance = diff.Length();
        var direction = diff.Normalized();

        diff = direction * xeno.Comp.Range;

        MapCoordinates? barbedBarricadeStopPosition = null;
        RayCastResults? nearestBarbedHit = null;

        if (_net.IsServer)
        {
            var results = _physics.IntersectRay(
                origin.MapId,
                new CollisionRay(origin.Position, direction, (int) CollisionGroup.BarbedBarricade),
                diff.Length(),
                xeno.Owner,
                false
            );

            foreach (var result in results)
            {
                if (!HasComp<BarricadeComponent>(result.HitEntity) ||
                    !TryComp(result.HitEntity, out BarbedComponent? barbed) ||
                    !barbed.IsBarbed)
                    continue;

                nearestBarbedHit = result;
                break;
            }

            if (nearestBarbedHit != null)
            {
                barbedBarricadeStopPosition = new MapCoordinates(
                    nearestBarbedHit.Value.HitPos - direction * 1.0f,
                    origin.MapId
                );
            }
        }

        var active = EnsureComp<XenoActiveLungeComponent>(xeno);

        active.BarbedBarricadeStopPosition = barbedBarricadeStopPosition;
        active.Origin = origin;
        active.Charge = diff;
        active.Target = target;
        active.TargetCoordinates = targetMapCoordinates;
        active.Range = xeno.Comp.Range;
        active.StunTime = xeno.Comp.StunTime;
        active.LungeHasBeenBlockedByBarbedBarricade = false;

        // ND edit
        active.DistanceBetweenBarbedBarricadeAndTarget = nearestBarbedHit.HasValue
            ? targetDistance - nearestBarbedHit.Value.Distance
            : 0f;

        active.BarbedBarricade = nearestBarbedHit?.HitEntity;

        Dirty(xeno);

        _rmcObstacleSlamming.MakeImmune(xeno, 0.5f);

        // ND edit
        _throwing.TryThrow(xeno, diff, 30, animated: false);

        if (!_physicsQuery.TryGetComponent(xeno, out var physics))
            return;

        foreach (var ent in _physics.GetContactingEntities(xeno.Owner, physics))
        {
            if (ent != target)
                continue;

            if (ApplyLungeHitEffects(xeno.Owner, ent, true))
                return;
        }
    }

    private void OnAttackAttempt(Entity<XenoLungeComponent> ent, ref MeleeAttackAttemptEvent args)
    {
        var netAttacker = GetNetEntity(ent);

        if (!TryComp(GetEntity(args.Target), out XenoLungeStunnedComponent? stunned) ||
            netAttacker != stunned.Stunner)
        {
            return;
        }

        switch (args.Attack)
        {
            case DisarmAttackEvent disarm:
                args.Attack = new LightAttackEvent(disarm.Target, netAttacker, disarm.Coordinates);
                break;
        }
    }

    private void OnXenoLungeHit(Entity<XenoActiveLungeComponent> xeno, ref ThrowDoHitEvent args)
    {
        if (!_mobState.IsAlive(xeno) || HasComp<StunnedComponent>(xeno))
        {
            RemCompDeferred<XenoActiveLungeComponent>(xeno);
            return;
        }

        ApplyLungeHitEffects(xeno.AsNullable(), args.Target, true);
    }

    private void OnXenoLungeLand(Entity<XenoActiveLungeComponent> ent, ref LandEvent args)
    {
        if (!ent.Comp.LungeHasBeenBlockedByBarbedBarricade && !_pulling.IsPulling(ent))
            ApplyLungeHitEffects(ent.AsNullable(), ent.Comp.Target, false);

        RemCompDeferred<XenoActiveLungeComponent>(ent);
    }

    private bool ApplyLungeHitEffects(Entity<XenoActiveLungeComponent?> xeno, EntityUid targetId, bool stopThrow, bool predicted = true)
    {
        if (!Resolve(xeno, ref xeno.Comp, false))
            return false;

        if (xeno.Comp.BarbedBarricade != null &&
            xeno.Comp.DistanceBetweenBarbedBarricadeAndTarget >= xeno.Comp.DistanceToBypassBarbedBarricade &&
            !xeno.Comp.LungeHasBeenBlockedByBarbedBarricade &&
            HasComp<BarricadeComponent>(xeno.Comp.BarbedBarricade) &&
            TryComp<BarbedComponent>(xeno.Comp.BarbedBarricade, out var detectedBarbed) &&
            detectedBarbed.IsBarbed)
        {
            HandleBarbedBarricadeHit((xeno.Owner, xeno.Comp), xeno.Comp.BarbedBarricade.Value);
            return true;
        }

        if (_mobState.IsDead(targetId))
            return false;

        if (HasComp<BarricadeComponent>(targetId) &&
            TryComp<BarbedComponent>(targetId, out var barbed) &&
            barbed.IsBarbed)
        {
            HandleBarbedBarricadeHit((xeno.Owner, xeno.Comp), targetId);
            return true;
        }

        if (stopThrow && !_deferredPhysics.TryQueueLandAndStopThrow(xeno))
            return true;

        var ev = new XenoLungeHitAttempt(xeno);
        RaiseLocalEvent(targetId, ref ev);

        if (ev.Cancelled)
            return true;

        if (!_xeno.CanAbilityAttackTarget(xeno, targetId) ||
            (_size.TryGetSize(targetId, out var size) && size >= RMCSizes.Big) ||
            (TryComp<XenoComponent>(targetId, out var xenoComp) && xenoComp.Tier >= 2))
        {
            return true;
        }

        if (_net.IsServer)
        {
            var stunTime = _xeno.TryApplyXenoDebuffMultiplier(targetId, xeno.Comp.StunTime);
            _stun.TryParalyze(targetId, stunTime, true);

            var stunned = EnsureComp<XenoLungeStunnedComponent>(targetId);
            stunned.ExpireAt = _timing.CurTime + stunTime;
            stunned.Stunner = GetNetEntity(xeno);
            Dirty(targetId, stunned);
        }

        if (TryComp(xeno, out MeleeWeaponComponent? melee))
        {
            melee.NextAttack = _timing.CurTime;
            Dirty(xeno, melee);
        }

        if (_net.IsClient && predicted)
        {
            var predictedEv = new XenoLungePredictedHitEvent(
                GetNetEntity(targetId),
                _rmcLagCompensation.GetLastRealTick(null));

            RaiseNetworkEvent(predictedEv);

            if (_timing.InPrediction && _timing.IsFirstTimePredicted)
                RaisePredictiveEvent(predictedEv);
        }

        StopLunge(xeno);

        _transform.SetMapCoordinates(targetId, xeno.Comp.TargetCoordinates);

        var coordinates = _transform.GetMapCoordinates(xeno);

        if (xeno.Comp.TargetCoordinates.MapId == coordinates.MapId &&
            !xeno.Comp.TargetCoordinates.InRange(coordinates, 1.25f))
        {
            var distance = xeno.Comp.TargetCoordinates.Position - coordinates.Position;
            var length = distance.Length();

            // ND edit
            if (length > 0f)
            {
                var newPosition = coordinates.Offset(((length - 1.25f) / length) * distance);
                _transform.SetMapCoordinates(xeno, newPosition);
            }
        }

        xeno.Comp.AllowPullThroughBarbedBarricade = true;
        _pulling.TryStartPull(xeno, targetId);
        xeno.Comp.AllowPullThroughBarbedBarricade = false;

        Dirty(xeno);

        RemCompDeferred<XenoActiveLungeComponent>(xeno);

        return true;
    }

    private void HandleBarbedBarricadeHit(Entity<XenoActiveLungeComponent> xeno, EntityUid barricade)
    {
        if (xeno.Comp.LungeHasBeenBlockedByBarbedBarricade ||
            xeno.Comp.DistanceBetweenBarbedBarricadeAndTarget < xeno.Comp.DistanceToBypassBarbedBarricade)
            return;

        xeno.Comp.LungeHasBeenBlockedByBarbedBarricade = true;
        Dirty(xeno);

        var ev = new XenoLungeHitAttempt(xeno);
        RaiseLocalEvent(barricade, ref ev);

        StopLunge(xeno);
    }

    private void OnXenoLungeStunnedPullStopped(Entity<XenoLungeStunnedComponent> ent, ref PullStoppedMessage args)
    {
        if (args.PulledUid != ent.Owner)
            return;

        foreach (var effect in ent.Comp.Effects)
        {
            _statusEffects.TryRemoveStatusEffect(ent, effect);
        }

        RemCompDeferred<XenoLungeStunnedComponent>(ent.Owner);
    }

    private void OnXenoLungeHitAttempt(Entity<RMCLungeProtectionComponent> ent, ref XenoLungeHitAttempt args)
    {
        if (args.Cancelled)
            return;

        if (!TryComp(args.Lunging, out XenoActiveLungeComponent? lunging))
            return;

        lunging.AllowPullThroughBarbedBarricade = false;

        _stun.TryParalyze(args.Lunging, ent.Comp.StunDuration, true);

        if (_net.IsServer)
            _audio.PlayPvs(ent.Comp.BlockSound, args.Lunging);

        if (lunging.BarbedBarricadeStopPosition != null)
        {
            QueueLocalEvent(new XenoLungeBarbedKnockbackEvent(
                args.Lunging,
                lunging.BarbedBarricadeStopPosition.Value));

            StopLunge(args.Lunging);
        }
        else
        {
            StopLunge(args.Lunging);
        }

        var selfMessage = Loc.GetString(
            "rmc-obstacle-slam-self",
            ("object", Identity.Name(ent, EntityManager, args.Lunging)));

        _popup.PopupClient(selfMessage, args.Lunging, args.Lunging, PopupType.MediumCaution);

        args.Cancelled = true;
    }

    private void XenoLungeBarbedKnockbackEvent(XenoLungeBarbedKnockbackEvent args)
    {
        var coordinates = _transform.GetMapCoordinates(args.Lunging);
        var displacement = args.StopPosition.Position - coordinates.Position;

        _throwing.TryThrow(
            args.Lunging,
            displacement,
            30,
            animated: false,
            compensateFriction: true);
    }

    private void StopLunge(EntityUid lunging)
    {
        if (!_physicsQuery.TryGetComponent(lunging, out var physics))
            return;

        _physics.SetLinearVelocity(lunging, Vector2.Zero, body: physics);
        _physics.SetBodyStatus(lunging, physics, BodyStatus.OnGround);
    }

    public override void Update(float frameTime)
    {
        var time = _timing.CurTime;
        var stunnedQuery = EntityQueryEnumerator<XenoLungeStunnedComponent>();

        while (stunnedQuery.MoveNext(out var uid, out var stunned))
        {
            if (time < stunned.ExpireAt)
                continue;

            RemCompDeferred<XenoLungeStunnedComponent>(uid);
        }
    }
}

[ByRefEvent]
public record struct XenoLungeHitAttempt(EntityUid Lunging, bool Cancelled = false);

public sealed class XenoLungeBarbedKnockbackEvent : EntityEventArgs
{
    public EntityUid Lunging { get; }
    public MapCoordinates StopPosition { get; }

    public XenoLungeBarbedKnockbackEvent(EntityUid lunging, MapCoordinates stopPosition)
    {
        Lunging = lunging;
        StopPosition = stopPosition;
    }
}