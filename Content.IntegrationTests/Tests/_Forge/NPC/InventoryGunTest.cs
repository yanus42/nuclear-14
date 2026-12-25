#nullable enable

using System.Collections.Generic;
using System.Linq;
using Content.Server._Forge.NPC;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared._Forge.Weapons.Ranged.Components;
using Content.Shared._Nuclear14.NPC;
using Content.Shared.Clothing.Components;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Damage.Systems;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Roles;
using Content.Shared.Station;
using Content.Shared.Storage;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Wieldable.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Forge.NPC;

[TestFixture]
public sealed class InventoryGunTest
{
    [Test]
    public async Task SmgBursts()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.EntMan;
        EntityUid npc = default, gun = default;
        var shots = new List<int>();
        var previous = 0;
        var burstSize = 0;
        var cooldown = TimeSpan.Zero;

        await server.WaitAssertion(() =>
        {
            server.System<Content.Server.Gravity.GravitySystem>().EnableGravity(map.Grid.Owner);
            var maps = server.System<SharedMapSystem>();
            for (var x = 0; x < 20; x++)
            for (var y = 0; y < 13; y++)
                maps.SetTile(map.Grid, new Vector2i(x, y), map.Tile.Tile);

            var player = entities.SpawnAttachedTo("MobHuman", new EntityCoordinates(map.Grid.Owner, 13.5f, 6.5f));
            server.PlayerMan.SetAttachedEntity(pair.Player!, player);
            server.System<SharedGodmodeSystem>().EnableGodmode(player);
            npc = entities.SpawnAttachedTo("N14MobEnforcerTrooper",
                new EntityCoordinates(map.Grid.Owner, 6.5f, 6.5f));
            var config = entities.GetComponent<NPCInventoryGunComponent>(npc);
            burstSize = config.ShotsPerBurst;
            cooldown = config.BurstCooldown;
            Assert.That(burstSize, Is.GreaterThan(1));
            Assert.That(server.System<GunSystem>().TryGetGun(npc, out gun, out _), Is.True);
        });

        for (var i = 0; i < pair.SecondsToTicks(12f) && shots.Count < burstSize * 2; i++)
        {
            await pair.RunTicksSync(1);
            await server.WaitPost(() =>
            {
                var ammo = new GetAmmoCountEvent { UnspentOnly = true };
                entities.EventBus.RaiseLocalEvent(gun, ref ammo);
                if (ammo.Count < previous)
                    shots.Add(i);
                previous = ammo.Count;
            });
        }

        Assert.That(shots, Has.Count.EqualTo(burstSize * 2));
        for (var i = 1; i < shots.Count; i++)
        {
            var interval = server.Timing.TickPeriod * (shots[i] - shots[i - 1]);
            if (i == burstSize)
                Assert.That(interval, Is.GreaterThanOrEqualTo(cooldown));
            else
                Assert.That(interval, Is.LessThan(cooldown));
        }

        // Let the last projectiles leave play before the test grid is deleted.
        await server.WaitPost(() => server.System<Content.Server.NPC.Systems.NPCSystem>().SleepNPC(npc));
        await pair.RunSeconds(1f);
        await server.WaitPost(() => server.PlayerMan.SetAttachedEntity(pair.Player!, null));
        await pair.RunTicksSync(3);
        await pair.CleanReturnAsync();
    }

    [TestCase("N14MobRaiderPsychoRanged2", "N14WeaponPistol10mmPipe")]
    [TestCase("N14MobRaiderBoss3", "N14WeaponSMG10mmPipe")]
    [TestCase("N14MobRaiderBoss4", "N14WeaponSMG12mmPipe")]
    [TestCase("N14MobRaiderSkrimisher3", "N14WeaponShotgunPipe")]
    [TestCase("N14MobRaiderSkrimisher2")]
    [TestCase("N14MobRaiderSkrimisher2", "N14WeaponShotgunDoubleBarrel", true)]
    [TestCase("N14MobEnforcerChief")]
    [TestCase("N14MobNPCRaiderTribeElder")]
    [TestCase("N14MobEnforcerWarden")]
    [TestCase("N14MobChineseAssaultRifle")]
    [TestCase("N14MobRaiderHunter", "N14WeaponSniperHunting")]
    [TestCase("N14MobRaiderHunter", "N14WeaponSniper308PipeRifle")]
    [TestCase("N14MobChinesePistol", "N14WeaponPistol9mmChinese")]
    [TestCase("N14MobChinesePowerArmor", "N14WeaponLMGchinese")]
    [TestCase("N14MobNPCRaiderPowerArmorBoss")]
    public async Task FightUntilEmpty(string prototype, string? weapon = null, bool disarm = false)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.EntMan;
        var inventory = server.System<InventorySystem>();
        var slots = server.System<ItemSlotsSystem>();
        EntityUid npc = default, gun = default;
        var reloading = false;
        var dropped = false;
        var resumed = false;
        var melee = false;

        int Ammo(EntityUid item)
        {
            var ev = new GetAmmoCountEvent { UnspentOnly = true };
            entities.EventBus.RaiseLocalEvent(item, ref ev);
            return ev.Count;
        }

        void LeaveTwo(EntityUid item)
        {
            // A power cell consumes one firing cost per request.
            for (var remaining = Ammo(item); remaining > 2; remaining--)
            {
                var take = new TakeAmmoEvent(1, new(), map.GridCoords, npc);
                entities.EventBus.RaiseLocalEvent(item, take);
            }
            Assert.That(Ammo(item), Is.EqualTo(2));
        }

        await server.WaitAssertion(() =>
        {
            server.System<Content.Server.Gravity.GravitySystem>().EnableGravity(map.Grid.Owner);
            var maps = server.System<SharedMapSystem>();
            for (var x = 0; x < 20; x++)
            for (var y = 0; y < 13; y++)
                maps.SetTile(map.Grid, new Vector2i(x, y), map.Tile.Tile);

            var player = entities.SpawnAttachedTo("MobHuman", new EntityCoordinates(map.Grid.Owner, 13.5f, 6.5f));
            server.PlayerMan.SetAttachedEntity(pair.Player!, player);
            server.System<SharedGodmodeSystem>().EnableGodmode(player);
            npc = entities.CreateEntityUninitialized(prototype, new EntityCoordinates(map.Grid.Owner, 6.5f, 6.5f));
            if (weapon != null)
            {
                // Pin one of the role's real rolls before the normal loadout system runs.
                var prototypes = server.ResolveDependency<IPrototypeManager>();
                var loadout = entities.GetComponent<LoadoutComponent>(npc);
                var kit = loadout.StartingGear!.Single(id =>
                    prototypes.Index<StartingGearPrototype>(id).Inhand.Single().Id == weapon);
                loadout.StartingGear = [kit];
            }
            entities.InitializeAndStartEntity(npc, doMapInit: true);
            // The test grid has no atmosphere. Keep both combatants alive for long reload cycles.
            server.System<SharedGodmodeSystem>().EnableGodmode(npc);
            Assert.That(server.System<GunSystem>().TryGetGun(npc, out gun, out _), Is.True);
            if (slots.GetItemOrNull(gun, "gun_magazine") is { } magazine)
                LeaveTwo(magazine);
            if (inventory.TryGetSlotEntity(npc, "pocket2", out var spare))
                LeaveTwo(spare.Value);
            else if (inventory.TryGetSlotEntity(npc, "belt", out var belt))
            {
                foreach (var item in entities.GetComponent<StorageComponent>(belt.Value).Container.ContainedEntities)
                {
                    if (entities.HasComponent<BallisticAmmoProviderComponent>(item))
                        LeaveTwo(item);
                }
            }
        });

        // The slowest hunter fires sixteen rounds at 0.5 Hz and reloads one round at a time.
        for (var i = 0; i < pair.SecondsToTicks(50f) && !melee; i += 4)
        {
            await pair.RunTicksSync(4);
            await server.WaitPost(() =>
            {
                reloading |= Ammo(gun) == 0 &&
                    entities.GetComponent<HTNComponent>(npc).Plan?.CurrentOperator is NPCReloadGunOperator;
                if (disarm && reloading && Ammo(gun) == 1 && !dropped)
                    dropped = server.System<SharedHandsSystem>().TryDrop(npc, gun);
                resumed |= reloading && Ammo(gun) > 0 && entities.HasComponent<NPCRangedCombatComponent>(npc);
                melee = entities.HasComponent<NPCMeleeCombatComponent>(npc);
            });
        }

        await server.WaitAssertion(() =>
        {
            var name = entities.GetComponent<MetaDataComponent>(gun).EntityPrototype!.ID;
            Assert.That(reloading, Is.True, name);
            Assert.That(melee, Is.True, $"{name}, {Ammo(gun)} rounds left");
            Assert.That(server.System<NPCInventoryGunSystem>().TryPlanReload(npc, out _), Is.False, name);
            if (disarm)
            {
                Assert.That(dropped, Is.True);
                Assert.That(Ammo(gun), Is.EqualTo(1));
                Assert.That(inventory.TryGetSlotEntity(npc, "belt", out var belt), Is.True);
                var rounds = entities.GetComponent<StorageComponent>(belt!.Value).Container.ContainedEntities;
                Assert.That(rounds.Count(entities.HasComponent<CartridgeAmmoComponent>), Is.EqualTo(5));
                Assert.That(server.System<GunSystem>().TryGetGun(npc, out _, out _), Is.False);
                return;
            }

            Assert.That(resumed, Is.True, name);
            Assert.That(Ammo(gun), Is.Zero, name);
            Assert.That(entities.GetComponent<HandsComponent>(npc).ActiveHandEntity, Is.EqualTo(gun), name);
        });
        // Let existing melee effects finish before deleting their owner and the test map.
        await server.WaitPost(() => server.System<Content.Server.NPC.Systems.NPCSystem>().SleepNPC(npc));
        await pair.RunSeconds(1f);
        await server.WaitPost(() => server.PlayerMan.SetAttachedEntity(pair.Player!, null));
        await pair.RunTicksSync(3);
        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ClearJam(bool disarm)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.EntMan;
        EntityUid npc = default, gun = default;
        GunConditionComponent condition = null!;
        var reloads = server.System<NPCInventoryGunSystem>();

        await server.WaitAssertion(() =>
        {
            npc = entities.SpawnAttachedTo("N14MobRaiderBoss3", map.GridCoords);
            server.System<SharedGodmodeSystem>().EnableGodmode(npc);
            Assert.That(server.System<GunSystem>().TryGetGun(npc, out gun, out _), Is.True);
            condition = entities.GetComponent<GunConditionComponent>(gun);
            condition.Jammed = true;
            Assert.That(reloads.TryPlanReload(npc, out var plan), Is.True);
            Assert.That(plan.Kind, Is.EqualTo(GunReloadKind.Unjam));
            Assert.That(reloads.TryReload(npc, plan), Is.True);
            Assert.That(entities.HasComponent<GunUnjammingComponent>(npc), Is.True);
            Assert.That(condition.Jammed, Is.True);
            if (disarm)
                Assert.That(server.System<SharedHandsSystem>().TryDrop(npc, gun), Is.True);
        });
        await pair.RunSeconds(condition.UnjamTime + 0.5f);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.HasComponent<GunUnjammingComponent>(npc), Is.False);
            Assert.That(condition.Jammed, Is.EqualTo(disarm));
            if (disarm)
                return;

            condition.Jammed = true;
            condition.Condition = condition.BrokenThreshold;
            Assert.That(reloads.TryPlanReload(npc, out _), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task StartingKits()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.EntMan;
        var inventory = server.System<InventorySystem>();
        var equipment = server.System<SharedStationSpawningSystem>();
        var reloads = server.System<NPCInventoryGunSystem>();
        var guns = server.System<GunSystem>();
        var prototypes = server.ResolveDependency<IPrototypeManager>();

        int Ammo(EntityUid item)
        {
            var ev = new GetAmmoCountEvent { UnspentOnly = true };
            entities.EventBus.RaiseLocalEvent(item, ref ev);
            return ev.Count;
        }

        await server.WaitAssertion(() =>
        {
            var tested = new HashSet<string>();
            foreach (var proto in prototypes.EnumeratePrototypes<EntityPrototype>())
            {
                if (!proto.Components.ContainsKey("NPCInventoryGun"))
                    continue;

                var npc = entities.SpawnAttachedTo(proto.ID, map.GridCoords);
                Assert.That(entities.HasComponent<GunComponent>(npc), Is.False, proto.ID);
                Assert.That(entities.HasComponent<BasicEntityAmmoProviderComponent>(npc), Is.False, proto.ID);
                Assert.That(entities.HasComponent<RechargeBasicEntityAmmoComponent>(npc), Is.False, proto.ID);
                Assert.That(entities.HasComponent<NpcGunSpriteComponent>(npc), Is.False, proto.ID);
                Assert.That(guns.TryGetGun(npc, out var held, out _), Is.True, proto.ID);
                Assert.That(entities.GetComponent<HandsComponent>(npc).ActiveHandEntity, Is.EqualTo(held), proto.ID);
                var options = entities.GetComponent<LoadoutComponent>(npc).StartingGear!;
                Assert.That(options.Count, Is.EqualTo(2), proto.ID);

                foreach (var option in options)
                {
                    var kit = prototypes.Index<StartingGearPrototype>(option);
                    var name = kit.Inhand.Single().Id;
                    if (!tested.Add(name))
                        continue;

                    // Equip every possible roll, including options that random spawning missed.
                    var wearer = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
                    entities.AddComponent<NPCInventoryGunComponent>(wearer);
                    equipment.EquipStartingGear(wearer, kit);
                    Assert.That(guns.TryGetGun(wearer, out var gun, out _), Is.True, name);
                    if (reloads.TryPlanReload(wearer, out var prep))
                    {
                        Assert.That(prep.Kind, Is.EqualTo(GunReloadKind.Ready), name);
                        Assert.That(reloads.TryReload(wearer, prep), Is.True, name);
                    }

                    Assert.That(Ammo(gun), Is.Positive, name);
                    if (entities.HasComponent<GunRequiresWieldComponent>(gun))
                        Assert.That(entities.GetComponent<WieldableComponent>(gun).Wielded, Is.True, name);

                    // Chambered weapons feed the next round after each shot.
                    for (var remaining = Ammo(gun); remaining > 0; remaining--)
                    {
                        var take = new TakeAmmoEvent(1, new(), map.GridCoords, wearer);
                        entities.EventBus.RaiseLocalEvent(gun, take);
                        Assert.That(take.Ammo, Has.Count.EqualTo(1), name);
                    }
                    Assert.That(Ammo(gun), Is.Zero, name);
                    Assert.That(reloads.TryPlanReload(wearer, out var plan), Is.True, name);
                    var spare = plan.Spare!.Value;
                    var belt = plan.Belt == null ? null : entities.GetComponent<StorageComponent>(plan.Belt.Value);
                    var reserve = plan.Kind == GunReloadKind.Round
                        ? belt!.Container.ContainedEntities.Count(entities.HasComponent<CartridgeAmmoComponent>)
                        : Ammo(spare);
                    Assert.That(reserve, Is.Positive, name);
                    if (plan.Kind == GunReloadKind.Round)
                        Assert.That(reserve, Is.EqualTo(kit.Storage["belt"].Count), name);

                    Assert.That(reloads.TryReload(wearer, plan), Is.True, name);
                    Assert.That(Ammo(gun), Is.Positive, name);
                    Assert.That(entities.GetComponent<HandsComponent>(wearer).ActiveHandEntity, Is.EqualTo(gun), name);
                    switch (plan.Kind)
                    {
                        case GunReloadKind.Magazine:
                            Assert.That(Ammo(gun), Is.EqualTo(reserve), name);
                            if (belt != null)
                                Assert.That(belt.Container.ContainedEntities, Is.Empty, name);
                            Assert.That(inventory.TryGetSlotEntity(wearer, "pocket2", out _), Is.False, name);
                            break;
                        case GunReloadKind.SpeedLoader:
                            Assert.That(Ammo(gun) + Ammo(spare), Is.EqualTo(reserve), name);
                            Assert.That(inventory.TryGetSlotEntity(wearer, "pocket2", out var loader), Is.True, name);
                            Assert.That(loader, Is.EqualTo(spare), name);
                            break;
                        case GunReloadKind.Round:
                            var left = belt!.Container.ContainedEntities
                                .Count(entities.HasComponent<CartridgeAmmoComponent>);
                            Assert.That(left, Is.EqualTo(reserve - 1), name);
                            Assert.That(entities.GetComponent<BallisticAmmoProviderComponent>(gun).Entities.Single(),
                                Is.EqualTo(spare), name);
                            break;
                    }
                }
            }

            Assert.That(tested, Does.Contain("N14WeaponMinigun"));
        });
        await pair.CleanReturnAsync();
    }
}
