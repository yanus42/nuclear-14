using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Content.Server.Hands.Systems;
using Content.Server.NPC.Components;
using Content.Server.Storage.Components;
using Content.Server.Weather;
using Content.Shared.ActionBlocker;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Clothing.Loadouts.Systems;
using Content.Shared.Damage;
using Content.Shared.Explosion.Components;
using Content.Shared.Hands.Components;
using Content.Shared.Interaction;
using Content.Shared.Inventory;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.NPC.Systems;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using Robust.Shared.Containers;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._Forge.NPC;

internal readonly record struct SupplyPlan(EntityUid Gun, EntityUid Belt, EntityUid Item, EntityUid? Target);

public sealed partial class NPCCombatSuppliesSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private NpcFactionSystem _factions = default!;
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private SharedStorageSystem _storage = default!;
    [Dependency] private NPCCombatTacticsSystem _tactics = default!;
    [Dependency] private MobThresholdSystem _thresholds = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private WeatherSystem _weather = default!;
    [Dependency] private WieldableSystem _wield = default!;

    private readonly HashSet<Entity<MobStateComponent>> _nearby = new();

    public override void Initialize()
    {
        SubscribeLocalEvent<NPCCombatSuppliesComponent, MapInitEvent>(OnMapInit, after: [typeof(SharedLoadoutSystem)]);
        SubscribeLocalEvent<BallisticAmmoProviderComponent, GunShotEvent>(OnGunShot);
    }

    // The last round in a rifle or shotgun can end the gun task before the next planning cycle.
    private void OnGunShot(EntityUid gun, BallisticAmmoProviderComponent ammo, ref GunShotEvent args)
    {
        if (ammo.Count != 0 ||
            !TryComp<NPCCombatSuppliesComponent>(args.User, out var supplies) || supplies.Grenade == null ||
            !TryComp<NPCInventoryGunComponent>(args.User, out var weapon) ||
            !TryComp<NPCRangedCombatComponent>(args.User, out var combat) || !combat.TargetInLOS)
            return;

        var delay = Math.Max(0f, supplies.ThrowAfter - combat.ShootAccumulator);
        supplies.LastShot = (gun, combat.Target, _timing.CurTime + TimeSpan.FromSeconds(delay), weapon.NextShot);
    }

    private void OnMapInit(Entity<NPCCombatSuppliesComponent> ent, ref MapInitEvent args)
    {
        if (ent.Comp.StashGroup is not { } group ||
            !_inventory.TryGetSlotEntity(ent, "pocket1", out var stash) ||
            !TryComp<SpawnItemsOnUseComponent>(stash, out var loot) || loot.Uses != 1 ||
            !_inventory.TryGetSlotEntity(ent, "belt", out var belt) ||
            !TryComp<StorageComponent>(belt, out var storage))
            return;

        // The belt rolls injectors. Only raiders without one can roll other medicine in the stash.
        var injections = ent.Comp.Injections;
        var hasInjector = storage.Container.ContainedEntities.Any(item =>
            MetaData(item).EntityPrototype is { } proto && injections.ContainsKey(proto.ID));
        loot.Items.RemoveAll(entry => entry.GroupId == group &&
            (hasInjector || entry.PrototypeId is { } id && injections.ContainsKey(id)));
    }

    private bool CanAct(EntityUid uid)
    {
        return !HasComp<ActorComponent>(uid) &&
            TryComp<MobStateComponent>(uid, out var state) && state.CurrentState == MobState.Alive &&
            _blocker.CanInteract(uid, null);
    }

    internal bool TryPlan(EntityUid uid, out SupplyPlan plan)
    {
        plan = default;
        if (!TryComp<NPCCombatSuppliesComponent>(uid, out var supplies))
            return false;

        supplies.ThrowRange = null;
        if (supplies.RetryAfter > _timing.CurTime ||
            !CanAct(uid) || !_hands.TryGetActiveItem(uid, out var gun) || !HasComp<GunComponent>(gun) ||
            (!_hands.TryGetEmptyHand(uid, out _) &&
             (!TryComp<WieldableComponent>(gun, out var grip) || !grip.Wielded)) ||
            !_inventory.TryGetSlotEntity(uid, "belt", out var belt) ||
            !TryComp<StorageComponent>(belt, out var storage))
            return false;

        TryComp<NPCRangedCombatComponent>(uid, out var combat);
        EntityUid? grenade = null;
        foreach (var item in storage.Container.ContainedEntities)
        {
            if (MetaData(item).EntityPrototype is not { } proto)
                continue;

            if (supplies.Grenade == proto.ID && HasComp<OnUseTimerTriggerComponent>(item) &&
                !HasComp<ActiveTimerTriggerComponent>(item))
                grenade = item;
            else if (TryGetInjection(uid, item, supplies, out var healing, out _) &&
                     (healing || combat is { TargetInLOS: true }))
            {
                plan = new SupplyPlan(gun.Value, belt.Value, item, null);
                return true;
            }
        }

        if (grenade == null || supplies.RetryThrowAfter > _timing.CurTime)
            return false;

        EntityUid target;
        if (combat != null)
        {
            if (!combat.TargetInLOS || !Exists(combat.Target))
                return false;
            target = combat.Target;
        }
        else if (supplies.LastShot is not { } shot || shot.Gun != gun || _timing.CurTime < shot.ReadyAt ||
                 _timing.CurTime >= shot.Expires || !_tactics.TryGetPursuitTarget(uid, out target, out _) ||
                 target != shot.Target)
            return false;

        supplies.ThrowRange = Comp<HandsComponent>(uid).ThrowRange;
        if (combat != null && combat.ShootAccumulator < supplies.ThrowAfter ||
            !InThrowRange(uid, target, supplies))
            return false;

        if (HasAllyNear(uid, target, supplies.AllyClearance))
        {
            supplies.ThrowRange = null;
            supplies.RetryThrowAfter = _timing.CurTime + TimeSpan.FromSeconds(1);
            return false;
        }

        if (combat == null && !ClearThrow(uid, target))
            return false;

        plan = new SupplyPlan(gun.Value, belt.Value, grenade.Value, target);
        return true;
    }

    private bool Wounded(EntityUid uid, float threshold)
    {
        return TryComp<DamageableComponent>(uid, out var damage) &&
            _thresholds.TryGetIncapPercentage(uid, damage.TotalDamage, out var fraction) &&
            fraction.Value >= threshold && fraction.Value < 1;
    }

    private bool TryGetInjection(EntityUid uid, EntityUid item, NPCCombatSuppliesComponent supplies,
        out bool healing, [NotNullWhen(true)] out Solution? blood)
    {
        healing = false;
        blood = null;
        if (!TryComp<HyposprayComponent>(item, out var hypo) || MetaData(item).EntityPrototype is not { } proto ||
            !supplies.Injections.TryGetValue(proto.ID, out var threshold))
            return false;

        healing = threshold > 0f;
        if (healing && (supplies.NextHeal > _timing.CurTime || !Wounded(uid, threshold)))
            return false;

        return _solutions.TryGetSolution(item, hypo.SolutionName, out _, out var solution) && solution.Volume > 0 &&
            _solutions.TryGetInjectableSolution(uid, out _, out blood) && blood.AvailableVolume > 0;
    }

    private bool InThrowRange(EntityUid uid, EntityUid target, NPCCombatSuppliesComponent supplies)
    {
        return TryComp<HandsComponent>(uid, out var hands) && TryComp(target, out TransformComponent? enemy) &&
            Transform(uid).Coordinates.TryDistance(EntityManager, _transform, enemy.Coordinates, out var distance) &&
            distance >= supplies.MinThrowDistance && distance <= hands.ThrowRange;
    }

    private bool ClearThrow(EntityUid uid, EntityUid target)
    {
        return _weather.CanSeeThroughWeather(uid, target) &&
            _interaction.InRangeUnobstructed(uid, target, Comp<HandsComponent>(uid).ThrowRange) &&
            _tactics.HasFiringLine(uid, target);
    }

    internal bool TryDraw(EntityUid uid, SupplyPlan plan, out TimeSpan delay)
    {
        delay = default;
        if (!TryComp<NPCCombatSuppliesComponent>(uid, out var supplies) || !CanAct(uid) ||
            !_hands.TryGetActiveItem(uid, out var held) || held != plan.Gun ||
            !_inventory.TryGetSlotEntity(uid, "belt", out var belt) || belt != plan.Belt ||
            !TryComp<StorageComponent>(belt, out var storage) || !storage.Container.Contains(plan.Item))
            return false;

        supplies.ThrowRange = null;
        var drawTime = plan.Target != null ? supplies.GrenadeDrawTime ?? supplies.DrawTime : supplies.DrawTime;
        var retry = _timing.CurTime + drawTime + TimeSpan.FromSeconds(3);
        if (plan.Target is { } target)
        {
            supplies.RetryThrowAfter = retry;
            if (!InThrowRange(uid, target, supplies))
                return false;
        }
        else
        {
            if (!TryGetInjection(uid, plan.Item, supplies, out _, out _))
                return false;

            supplies.RetryAfter = retry;
        }

        if (TryComp<WieldableComponent>(plan.Gun, out var grip) && grip.Wielded &&
            !_wield.TryUnwield(plan.Gun, grip, uid))
            return false;

        if (!_hands.TryGetEmptyHand(uid, out _) || !_hands.TryPickupAnyHand(uid, plan.Item) ||
            !_hands.TrySelect(uid, plan.Item))
        {
            PutAway(uid, plan);
            return false;
        }

        delay = drawTime;
        return true;
    }

    internal bool IsHolding(EntityUid uid, SupplyPlan plan)
    {
        return CanAct(uid) && _hands.TryGetActiveItem(uid, out var held) && held == plan.Item &&
            _hands.IsHolding(uid, plan.Gun, out _) && _blocker.CanUseHeldEntity(uid, plan.Item);
    }

    internal bool TryUse(EntityUid uid, SupplyPlan plan)
    {
        if (!TryComp<NPCCombatSuppliesComponent>(uid, out var supplies) || !IsHolding(uid, plan))
            return false;

        if (plan.Target is not { } target)
        {
            if (!TryGetInjection(uid, plan.Item, supplies, out var healing, out var blood))
                return false;

            var before = blood.Volume;
            var injected = _hands.TryUseItemInHand(uid) && blood.Volume > before;
            if (healing && injected)
                supplies.NextHeal = _timing.CurTime + supplies.HealCooldown;

            return injected;
        }

        if (!TryComp<MobStateComponent>(target, out var state) || state.CurrentState != MobState.Alive ||
            _factions.IsEntityFriendly(uid, target) || !InThrowRange(uid, target, supplies) ||
            _containers.IsEntityInContainer(uid) || _containers.IsEntityInContainer(target) ||
            !_hands.CanDrop(uid, plan.Item) || !_blocker.CanThrow(uid, plan.Item) ||
            HasComp<ActiveTimerTriggerComponent>(plan.Item) ||
            _timing.CurTime < Comp<HandsComponent>(uid).NextThrowTime ||
            !ClearThrow(uid, target) || HasAllyNear(uid, target, supplies.AllyClearance))
            return false;

        if (!_hands.TryUseItemInHand(uid) || !HasComp<ActiveTimerTriggerComponent>(plan.Item))
            return false;

        // Aim for the grenade to stop at the target after sliding.
        _hands.ThrowHeldItem(uid, Transform(target).Coordinates, compensateFriction: true);
        return !_hands.IsHolding(uid, plan.Item, out _);
    }

    private bool HasAllyNear(EntityUid uid, EntityUid target, float range)
    {
        _nearby.Clear();
        _lookup.GetEntitiesInRange(_transform.GetMapCoordinates(target), range, _nearby);
        foreach (var (other, state) in _nearby)
        {
            if (other != uid && other != target && state.CurrentState == MobState.Alive &&
                _factions.IsEntityFriendly(uid, other))
                return true;
        }

        return false;
    }

    internal void PutAway(EntityUid uid, SupplyPlan plan)
    {
        if (HasComp<ActorComponent>(uid) || !HasComp<HandsComponent>(uid))
            return;

        if (_hands.IsHolding(uid, plan.Item, out _) &&
            (HasComp<ActiveTimerTriggerComponent>(plan.Item) ||
             !_inventory.TryGetSlotEntity(uid, "belt", out var belt) || belt != plan.Belt ||
             !_storage.Insert(plan.Belt, plan.Item, out _, user: uid)))
            _hands.TryDrop(uid, plan.Item);

        if (_hands.TrySelect(uid, plan.Gun) && HasComp<GunRequiresWieldComponent>(plan.Gun) &&
            TryComp<WieldableComponent>(plan.Gun, out var grip) && !grip.Wielded && CanAct(uid))
            _wield.TryWield(plan.Gun, grip, uid);
    }
}
