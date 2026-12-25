using System.Linq;
using Content.Server._Forge.NPC;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared._Nuclear14.NPC;
using Content.Shared.Clothing.Components;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Damage.Systems;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Roles;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Forge.NPC;

[TestFixture]
public sealed class PistolRaiderTest
{
    [Test]
    public async Task PistolLoadouts()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.EntMan;
        var inventory = server.System<InventorySystem>();
        var slots = server.System<ItemSlotsSystem>();
        var guns = server.System<GunSystem>();
        var prototypes = server.ResolveDependency<IPrototypeManager>();

        await server.WaitAssertion(() =>
        {
            var nine = ("N14WeaponPistol9mm", "N14MagazinePistol9mm");
            var ten = ("N14WeaponPistol10mm", "N14MagazinePistol10mm");
            var pipe = ("N14WeaponPistol10mmPipe", "N14MagazinePistol10mm");
            foreach (var (suffix, first, second) in new[]
            {
                ("", nine, ten),
                ("2", pipe, ten),
                ("3", nine, pipe),
                ("4", nine, ten),
            })
            {
                var npc = entities.SpawnAttachedTo($"N14MobRaiderPsychoRanged{suffix}", map.GridCoords);
                var options = entities.GetComponent<LoadoutComponent>(npc).StartingGear!;
                var pairs = options.Select(id => prototypes.Index<StartingGearPrototype>(id))
                    .Select(gear => (gear.Inhand.Single().Id, gear.Equipment["pocket2"].Id));
                Assert.That(pairs, Is.EquivalentTo(new[] { first, second }), suffix);
                Assert.That(entities.HasComponent<GunComponent>(npc), Is.False);
                Assert.That(entities.HasComponent<BasicEntityAmmoProviderComponent>(npc), Is.False);
                Assert.That(entities.HasComponent<RechargeBasicEntityAmmoComponent>(npc), Is.False);
                Assert.That(entities.HasComponent<NpcGunSpriteComponent>(npc), Is.False);
                Assert.That(inventory.TryGetSlotEntity(npc, "outerClothing", out _), Is.True);
                Assert.That(inventory.TryGetSlotEntity(npc, "pocket1", out _), Is.True);
                Assert.That(inventory.TryGetSlotEntity(npc, "pocket2", out var spare), Is.True);
                Assert.That(guns.TryGetGun(npc, out var pistol, out _), Is.True);
                Assert.That(entities.GetComponent<HandsComponent>(npc).ActiveHandEntity, Is.EqualTo(pistol));
                Assert.That(slots.TryGetSlot(pistol, "gun_magazine", out var slot), Is.True);
                Assert.That(slot!.Item, Is.Not.Null.And.Not.EqualTo(spare));
                Assert.That(slots.CanInsert(pistol, spare!.Value, npc, slot, swap: true), Is.True);
                Assert.That(entities.GetComponent<BallisticAmmoProviderComponent>(spare.Value).Count, Is.Positive);
                Assert.That(server.System<SharedHandsSystem>().TryDrop(npc, pistol), Is.True);
                Assert.That(guns.TryGetGun(npc, out _, out _), Is.False);
            }

            var robot = entities.SpawnAttachedTo("N14MobRobotHostileMrHandyGun", map.GridCoords);
            Assert.That(guns.TryGetGun(robot, out var builtIn, out _), Is.True);
            Assert.That(builtIn, Is.EqualTo(robot));
            Assert.That(entities.HasComponent<NPCInventoryGunComponent>(robot), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    public enum ReloadCase
    {
        Complete,
        Disarm,
        WrongMagazine,
        EmptySpare,
    }

    [TestCase(ReloadCase.Complete)]
    [TestCase(ReloadCase.Disarm)]
    [TestCase(ReloadCase.WrongMagazine)]
    [TestCase(ReloadCase.EmptySpare)]
    public async Task FightWithOneSpare(ReloadCase scenario)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.EntMan;
        var inventory = server.System<InventorySystem>();
        var slots = server.System<ItemSlotsSystem>();
        EntityUid npc = default, gun = default, spare = default, original = default, replacement = default;
        var disarm = scenario == ReloadCase.Disarm;
        var completed = scenario == ReloadCase.Complete;

        int Ammo(EntityUid item)
        {
            var ev = new GetAmmoCountEvent();
            entities.EventBus.RaiseLocalEvent(item, ref ev);
            return ev.Count;
        }

        async Task<bool> WaitUntil(Func<bool> condition, float timeout)
        {
            var done = false;
            for (var i = 0; i < pair.SecondsToTicks(timeout) && !done; i += 3)
            {
                await pair.RunTicksSync(3);
                await server.WaitPost(() => done = condition());
            }
            return done;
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
            entities.SpawnAttachedTo("N14SpawnMobRaiderPsychoRanged",
                new EntityCoordinates(map.Grid.Owner, 6.5f, 6.5f));
            var raiders = entities.EntityQueryEnumerator<NPCInventoryGunComponent, TransformComponent>();
            while (raiders.MoveNext(out var candidate, out _, out var xform))
            {
                if (xform.GridUid == map.Grid.Owner)
                    npc = candidate;
            }

            Assert.That(npc.IsValid(), Is.True);
            // The test grid has no air. Suffocation would interrupt the reload for a stimpak.
            server.System<SharedGodmodeSystem>().EnableGodmode(npc);
            Assert.That(server.System<GunSystem>().TryGetGun(npc, out gun, out _), Is.True);
            original = slots.GetItemOrNull(gun, "gun_magazine")!.Value;
            Assert.That(inventory.TryGetSlotEntity(npc, "pocket2", out var reserve), Is.True);
            spare = reserve!.Value;
            // Leave exactly three rounds in the real spare magazine.
            var take = new TakeAmmoEvent(Ammo(spare) - 3, new(), map.GridCoords, npc);
            entities.EventBus.RaiseLocalEvent(spare, take);
            Assert.That(Ammo(spare), Is.EqualTo(3));
        });

        Assert.That(await WaitUntil(() => Ammo(gun) == 0 &&
            entities.GetComponent<HTNComponent>(npc).Plan?.CurrentOperator is NPCReloadGunOperator, 26f),
            Is.True, "The raider should fire the first magazine and begin reloading.");
        var clientNpc = pair.ToClientUid(npc);
        var clientGun = pair.ToClientUid(gun);
        await pair.Client.WaitAssertion(() =>
        {
            var hands = pair.Client.EntMan.GetComponent<HandsComponent>(clientNpc);
            Assert.That(hands.ActiveHandEntity, Is.EqualTo(clientGun));
            Assert.That(hands.ShowInHands, Is.True);
            Assert.That(hands.RevealedLayers[hands.ActiveHand!.Location], Is.Not.Empty);
        });
        await pair.RunSeconds(1f);
        await server.WaitAssertion(() =>
        {
            Assert.That(slots.GetItemOrNull(gun, "gun_magazine"), Is.EqualTo(original));
            Assert.That(Ammo(original), Is.Zero);
            if (disarm)
                Assert.That(server.System<SharedHandsSystem>().TryDrop(npc, gun), Is.True);
            if (scenario == ReloadCase.EmptySpare)
            {
                var take = new TakeAmmoEvent(Ammo(spare), new(), map.GridCoords, npc);
                entities.EventBus.RaiseLocalEvent(spare, take);
                Assert.That(Ammo(spare), Is.Zero);
            }
            if (scenario == ReloadCase.WrongMagazine)
            {
                Assert.That(inventory.TryUnequip(npc, "pocket2"), Is.True);
                var location = entities.GetComponent<TransformComponent>(npc).Coordinates;
                replacement = entities.SpawnAttachedTo("N14MagazineSMG9mm", location);
                Assert.That(inventory.TryEquip(npc, replacement, "pocket2"), Is.True);
            }
        });

        if (completed)
        {
            Assert.That(await WaitUntil(() => slots.GetItemOrNull(gun, "gun_magazine") == spare, 4f), Is.True);
            await server.WaitAssertion(() =>
            {
                Assert.That(Ammo(gun), Is.EqualTo(3));
                Assert.That(Ammo(spare), Is.EqualTo(2));
                Assert.That(server.System<SharedContainerSystem>().IsEntityInContainer(original), Is.False);
                Assert.That(slots.GetItemOrNull(gun, "gun_chamber"), Is.Not.Null);
                Assert.That(inventory.TryGetSlotEntity(npc, "pocket2", out _), Is.False);
                Assert.That(entities.GetComponent<HandsComponent>(npc).ActiveHandEntity, Is.EqualTo(gun));
            });
        }

        Assert.That(await WaitUntil(() => entities.HasComponent<NPCMeleeCombatComponent>(npc), 12f), Is.True);
        await pair.RunSeconds(3f);
        await pair.Client.WaitAssertion(() =>
        {
            var hands = pair.Client.EntMan.GetComponent<HandsComponent>(clientNpc);
            Assert.That(hands.ActiveHandEntity, Is.EqualTo(disarm ? null : (EntityUid?) clientGun));
            if (disarm)
                Assert.That(hands.RevealedLayers.Values.All(layers => layers.Count == 0), Is.True);
        });
        await server.WaitAssertion(() =>
        {
            Assert.That(Ammo(gun), Is.Zero);
            Assert.That(Ammo(spare), Is.EqualTo(completed || scenario == ReloadCase.EmptySpare ? 0 : 3));
            Assert.That(slots.GetItemOrNull(gun, "gun_magazine"), Is.EqualTo(completed ? spare : original));
            Assert.That(entities.HasComponent<NPCRangedCombatComponent>(npc), Is.False);
            if (!completed)
            {
                Assert.That(inventory.TryGetSlotEntity(npc, "pocket2", out var reserve), Is.True);
                Assert.That(reserve, Is.EqualTo(scenario == ReloadCase.WrongMagazine ? replacement : spare));
            }
            if (disarm)
                Assert.That(server.System<GunSystem>().TryGetGun(npc, out _, out _), Is.False);
        });
        await server.WaitPost(() => server.PlayerMan.SetAttachedEntity(pair.Player!, null));
        await pair.RunTicksSync(3);
        await pair.CleanReturnAsync();
    }
}
