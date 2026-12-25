using Content.Server.NPC.Components;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared._Forge.Weapons.Ranged.Components;
using Content.Shared._Forge.Weapons.Ranged.Systems;
using Content.Shared.ActionBlocker;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Inventory;
using Content.Shared.Item;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Whitelist;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._Forge.NPC;

internal enum GunReloadKind : byte
{
    Ready,
    Unjam,
    Magazine,
    SpeedLoader,
    Round,
}

internal readonly record struct GunReload(
    EntityUid Gun,
    GunReloadKind Kind,
    EntityUid? Spare = null,
    string? Pocket = null,
    EntityUid? Magazine = null,
    EntityUid? Belt = null,
    int Loaded = 0);

public sealed partial class NPCInventoryGunSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private GunSystem _guns = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private SharedStorageSystem _storage = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private EntityWhitelistSystem _whitelist = default!;
    [Dependency] private WieldableSystem _wield = default!;

    private const string MagazineSlot = "gun_magazine";

    public override void Initialize()
    {
        SubscribeLocalEvent<NPCInventoryGunComponent, ShotAttemptedEvent>(OnShotAttempt);
        SubscribeLocalEvent<NPCInventoryGunComponent, SelfBeforeGunShotEvent>(OnGunShot);
    }

    private void OnShotAttempt(Entity<NPCInventoryGunComponent> ent, ref ShotAttemptedEvent args)
    {
        if (args.Cancelled || HasComp<ActorComponent>(ent) || !TryComp<NPCRangedCombatComponent>(ent, out var combat))
            return;

        if (_timing.CurTime < ent.Comp.NextShot || ent.Comp.FireRate <= 0f)
        {
            args.Cancel();
            return;
        }

        // A jam can interrupt an active attack while the magazine still has ammunition.
        if (TryComp<GunConditionComponent>(args.Used.Owner, out var condition) && condition.Jammed)
        {
            combat.Status = CombatStatus.NoWeapon;
            args.Cancel();
            return;
        }

        if (ent.Comp.ShotsPerBurst > 1 &&
            (ent.Comp.BurstTarget != combat.Target || _timing.CurTime >= ent.Comp.NextShot + ent.Comp.BurstCooldown))
        {
            ent.Comp.BurstShots = 0;
            ent.Comp.BurstTarget = combat.Target;
        }

        ent.Comp.NextShot = _timing.CurTime + TimeSpan.FromSeconds(1f / ent.Comp.FireRate);
    }

    // The gun has taken ammo at this point. Blocked attempts and empty clicks do not count.
    private void OnGunShot(Entity<NPCInventoryGunComponent> ent, ref SelfBeforeGunShotEvent args)
    {
        if (ent.Comp.ShotsPerBurst <= 1 || args.Cancelled || HasComp<ActorComponent>(ent) ||
            !HasComp<NPCRangedCombatComponent>(ent))
            return;

        if (++ent.Comp.BurstShots < ent.Comp.ShotsPerBurst)
            return;

        ent.Comp.BurstShots = 0;
        var ready = _timing.CurTime + ent.Comp.BurstCooldown;
        if (ready > ent.Comp.NextShot)
            ent.Comp.NextShot = ready;
    }

    private bool TryGetHeldGun(EntityUid uid, out EntityUid gun)
    {
        gun = default;
        if (!HasComp<NPCInventoryGunComponent>(uid) || HasComp<ActorComponent>(uid) ||
            !_hands.TryGetActiveItem(uid, out var held) || !HasComp<GunComponent>(held) ||
            !_blocker.CanInteract(uid, held.Value) || !_blocker.CanUseHeldEntity(uid, held.Value))
            return false;

        gun = held.Value;
        return true;
    }

    internal bool TryPlanReload(EntityUid uid, out GunReload reload, bool continueLoading = false)
    {
        reload = default;
        if (!TryGetHeldGun(uid, out var gun))
            return false;

        if (TryComp<GunConditionComponent>(gun, out var condition) && condition.Jammed)
        {
            if (SharedGunConditionSystem.IsBroken(condition))
                return false;

            reload = new GunReload(gun, GunReloadKind.Unjam);
            return true;
        }

        var count = CountAmmo(gun);
        var wielded = TryComp<WieldableComponent>(gun, out var wieldable) && wieldable.Wielded;
        if (count > 0 && !continueLoading)
        {
            var needsGrip = HasComp<GunRequiresWieldComponent>(gun) && wieldable != null &&
                !wielded && _wield.CanWield(gun, wieldable, uid, quiet: true);
            reload = new GunReload(gun, GunReloadKind.Ready);
            return needsGrip || _guns.NeedsChambering(gun);
        }

        if (!wielded && !HasComp<MultiHandedItemComponent>(gun) && !_hands.TryGetEmptyHand(uid, out _))
            return false;

        var pockets = _inventory.GetSlotEnumerator(uid, SlotFlags.POCKET);
        while (pockets.NextItem(out var item, out var pocket))
        {
            if (_inventory.CanUnequip(uid, pocket.Name, out _) &&
                TryPlanItem(uid, gun, item, count, pocket.Name, null, out reload))
                return true;
        }

        if (!_inventory.TryGetSlotEntity(uid, "belt", out var belt) ||
            !TryComp<StorageComponent>(belt, out var storage))
            return false;

        foreach (var item in storage.Container.ContainedEntities)
        {
            if (TryPlanItem(uid, gun, item, count, null, belt, out reload))
                return true;
        }

        return false;
    }

    private bool TryPlanItem(EntityUid uid, EntityUid gun, EntityUid item, int count,
        string? pocket, EntityUid? belt, out GunReload reload)
    {
        reload = default;
        if (TryComp<BallisticAmmoProviderComponent>(gun, out var tube))
        {
            if (count >= tube.Capacity || !TryComp<CartridgeAmmoComponent>(item, out var cartridge) ||
                cartridge.Spent || !_whitelist.IsWhitelistPass(tube.Whitelist, item))
                return false;

            reload = new GunReload(gun, GunReloadKind.Round, item, pocket, Belt: belt, Loaded: count);
            return true;
        }

        if (count > 0 || CountAmmo(item) <= 0)
            return false;

        if (TryComp<RevolverAmmoProviderComponent>(gun, out var revolver) &&
            HasComp<SpeedLoaderComponent>(item) && _whitelist.IsWhitelistPass(revolver.Whitelist, item))
        {
            reload = new GunReload(gun, GunReloadKind.SpeedLoader, item, pocket, Belt: belt);
            return true;
        }

        if (!_slots.TryGetSlot(gun, MagazineSlot, out var slot) ||
            !_slots.CanInsert(gun, item, uid, slot, swap: true))
            return false;

        reload = new GunReload(gun, GunReloadKind.Magazine, item, pocket, slot.Item, belt);
        return true;
    }

    private int CountAmmo(EntityUid item)
    {
        var ammo = new GetAmmoCountEvent { UnspentOnly = true };
        RaiseLocalEvent(item, ref ammo);
        return ammo.Count;
    }

    // While waiting, check the selected items without searching every pocket and belt slot again.
    internal bool HasReloadItems(EntityUid uid, GunReload reload)
    {
        if (!TryGetHeldGun(uid, out var gun) || gun != reload.Gun)
            return false;

        if (reload.Pocket is { } pocket)
            return _inventory.TryGetSlotEntity(uid, pocket, out var item) && item == reload.Spare;

        return reload.Spare is { } spare &&
            _inventory.TryGetSlotEntity(uid, "belt", out var belt) && belt == reload.Belt &&
            TryComp<StorageComponent>(belt, out var storage) && storage.Container.Contains(spare);
    }

    internal bool TryReload(EntityUid uid, GunReload reload)
    {
        // A magazine can be emptied or replaced without the gun ever leaving the active hand.
        if (!TryPlanReload(uid, out var current, reload.Loaded > 0) || current != reload)
            return false;

        var gun = reload.Gun;
        if (reload.Kind == GunReloadKind.Unjam)
            return HasComp<GunUnjammingComponent>(uid) || _hands.TryUseItemInHand(uid);

        if (reload.Kind == GunReloadKind.Ready)
            return ReadyGun(uid, gun);

        if (TryComp<WieldableComponent>(gun, out var wield) && wield.Wielded &&
            !_wield.TryUnwield(gun, wield, uid))
            return false;

        // A minigun occupies both hands even when not wielded. Set it down to change the box.
        var setDown = !_hands.TryGetEmptyHand(uid, out _) && HasComp<MultiHandedItemComponent>(gun);
        if (setDown && !_hands.TryDrop(uid, gun))
            return false;

        var loaded = LoadFromInventory(uid, reload);
        if (setDown && !_hands.TryPickupAnyHand(uid, gun))
            return false;

        // Finish inserting loose rounds before taking the weapon in both hands again.
        return _hands.TrySelect(uid, gun) && loaded &&
            (reload.Kind == GunReloadKind.Round || ReadyGun(uid, gun));
    }

    private bool LoadFromInventory(EntityUid uid, GunReload reload)
    {
        var spare = reload.Spare!.Value;
        if (reload.Pocket is { } pocket &&
            (!_inventory.TryUnequip(uid, pocket, out var removed, silent: true) || removed != spare))
            return false;

        if (!_hands.TryPickupAnyHand(uid, spare))
        {
            if (reload.Pocket != null)
                _inventory.TryEquip(uid, spare, reload.Pocket, silent: true);
            return false;
        }

        var loaded = _hands.TrySelect(uid, spare) && InsertAmmo(uid, reload, spare);
        if (loaded && reload.Kind != GunReloadKind.SpeedLoader)
            return true;

        // A short cylinder can leave live cartridges in the loader.
        var returned = reload.Belt is { } belt
            ? _storage.Insert(belt, spare, out _, user: uid)
            : _inventory.TryEquip(uid, spare, reload.Pocket!, silent: true);
        if (!returned)
            _hands.TryDrop(uid, spare);

        return loaded;
    }

    private bool InsertAmmo(EntityUid uid, GunReload reload, EntityUid spare)
    {
        var gun = reload.Gun;
        switch (reload.Kind)
        {
            case GunReloadKind.Round:
                var insert = new InteractUsingEvent(uid, spare, gun, Transform(gun).Coordinates);
                RaiseLocalEvent(gun, insert);
                return insert.Handled;
            case GunReloadKind.SpeedLoader:
                var revolver = Comp<RevolverAmmoProviderComponent>(gun);
                _guns.EmptyRevolver(gun, revolver, uid);
                return _guns.TryRevolverInsert(gun, revolver, spare, uid);
            case GunReloadKind.Magazine:
                return _slots.TryGetSlot(gun, MagazineSlot, out var slot) &&
                    (!slot.HasItem || _slots.TryEject(gun, slot, uid, out _)) &&
                    _slots.TryInsertFromHand(gun, slot, uid) && slot.Item == spare;
            default:
                return false;
        }
    }

    private bool ReadyGun(EntityUid uid, EntityUid gun)
    {
        if (!_guns.EnsureChambered(gun, uid))
            return false;

        return !HasComp<GunRequiresWieldComponent>(gun) ||
            TryComp<WieldableComponent>(gun, out var wield) && (wield.Wielded || _wield.TryWield(gun, wield, uid));
    }
}
