#nullable enable

using System.Linq;
using System.Numerics;
using Content.Server._Forge.NPC;
using Content.Server.NPC.Components;
using Content.Server.Storage.Components;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Clothing.Components;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.Explosion.Components;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.NPC.Systems;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Throwing;
using Content.Shared.Wieldable.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Forge.NPC;

[TestFixture]
public sealed class CombatSuppliesTest
{
    [Test]
    public async Task BothHandsBusy()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.EntMan;
        var hands = server.System<SharedHandsSystem>();
        var supplies = server.System<NPCCombatSuppliesSystem>();
        await server.WaitAssertion(() =>
        {
            var npc = entities.SpawnAttachedTo("N14MobRaiderPsychoRanged", map.GridCoords);
            Assert.That(server.System<InventorySystem>().TryGetSlotEntity(npc, "belt", out var belt), Is.True);
            var injector = entities.SpawnAttachedTo("N14Stimpak", map.GridCoords);
            Assert.That(server.System<SharedStorageSystem>().Insert(belt!.Value, injector, out _), Is.True);
            ProtoId<DamageTypePrototype> damageType = "Blunt";
            var damage = new DamageSpecifier(server.ResolveDependency<IPrototypeManager>().Index(damageType), 40);
            server.System<DamageableSystem>().TryChangeDamage(npc, damage, true);
            Assert.That(supplies.TryPlan(npc, out var plan), Is.True);
            var other = entities.SpawnAttachedTo("N14MagazinePistol9mm", map.GridCoords);
            Assert.That(hands.TryPickupAnyHand(npc, other), Is.True);
            Assert.That(supplies.TryPlan(npc, out _), Is.False);
            Assert.That(supplies.TryDraw(npc, plan, out _), Is.False);
            Assert.That(hands.IsHolding(npc, other, out _), Is.True);
            Assert.That(hands.IsHolding(npc, plan.Gun, out _), Is.True);
            Assert.That(entities.GetComponent<StorageComponent>(belt.Value).Container.Contains(plan.Item), Is.True);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task BeforeCritical(bool interrupt)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.EntMan;
        var inventory = server.System<InventorySystem>();
        var supplies = server.System<NPCCombatSuppliesSystem>();
        var solutions = server.System<SharedSolutionContainerSystem>();
        var damage = server.System<DamageableSystem>();
        var hands = server.System<SharedHandsSystem>();
        ProtoId<DamageTypePrototype> damageType = "Blunt";
        var blunt = server.ResolveDependency<IPrototypeManager>().Index(damageType);

        await server.WaitAssertion(() =>
        {
            var npc = entities.SpawnAttachedTo("N14MobRaiderHunter", map.GridCoords);
            Assert.That(inventory.TryGetSlotEntity(npc, "pocket1", out var stash), Is.True);
            var contents = entities.GetComponent<SpawnItemsOnUseComponent>(stash!.Value).Items;
            Assert.That(contents.Any(entry => entry.GroupId == "StashCash"), Is.True);
            Assert.That(inventory.TryGetSlotEntity(npc, "belt", out var belt), Is.True);
            var storage = entities.GetComponent<StorageComponent>(belt!.Value);
            var config = entities.GetComponent<NPCCombatSuppliesComponent>(npc);
            var injectors = storage.Container.ContainedEntities
                .Where(item => entities.HasComponent<HyposprayComponent>(item)).ToArray();
            Assert.That(injectors.Length, Is.LessThanOrEqualTo(1));
            Assert.That(contents.Any(entry => entry.GroupId == "StashMeds"), Is.EqualTo(injectors.Length == 0));
            Assert.That(contents.Any(entry =>
                entry.PrototypeId is { } id && config.Injections.ContainsKey(id)), Is.False);
            foreach (var item in injectors)
                entities.DeleteEntity(item);

            var injector = entities.SpawnAttachedTo("N14SuperStimpak", map.GridCoords);
            Assert.That(server.System<SharedStorageSystem>().Insert(belt.Value, injector, out _), Is.True);
            Assert.That(solutions.TryGetSolution(injector, "pen", out var pen, out var dose), Is.True);
            solutions.SplitSolution(pen!.Value, 6);
            Assert.That(solutions.TryGetInjectableSolution(npc, out var bloodstream, out var blood), Is.True);
            var before = blood!.Volume;

            var weapons = server.System<NPCInventoryGunSystem>();
            Assert.That(weapons.TryPlanReload(npc, out var grip), Is.True);
            Assert.That(weapons.TryReload(npc, grip), Is.True);
            var wield = entities.GetComponent<WieldableComponent>(grip.Gun);
            Assert.That(wield.Wielded, Is.True);

            // Crit at 80, death at 100. A super stimpak should be used at 52 damage.
            server.System<MobThresholdSystem>().SetMobStateThreshold(npc, 80, MobState.Critical);
            damage.TryChangeDamage(npc, new DamageSpecifier(blunt, 51), true);
            Assert.That(supplies.TryPlan(npc, out _), Is.False);
            damage.TryChangeDamage(npc, new DamageSpecifier(blunt, 1), true);
            Assert.That(supplies.TryPlan(npc, out var plan), Is.True);
            Assert.That(plan.Item, Is.EqualTo(injector));

            // A stale plan cannot make the hunter lower the rifle for an impossible injection.
            var capacity = blood.MaxVolume;
            solutions.SetCapacity(bloodstream!.Value, blood.Volume);
            Assert.That(supplies.TryPlan(npc, out _), Is.False);
            Assert.That(supplies.TryDraw(npc, plan, out _), Is.False);
            Assert.That(wield.Wielded, Is.True);
            solutions.SetCapacity(bloodstream.Value, capacity);

            Assert.That(supplies.TryDraw(npc, plan, out var delay), Is.True);
            Assert.That(delay, Is.EqualTo(entities.GetComponent<NPCCombatSuppliesComponent>(npc).DrawTime));
            Assert.That(wield.Wielded, Is.False);
            Assert.That(hands.IsHolding(npc, grip.Gun, out _), Is.True);
            Assert.That(entities.GetComponent<HandsComponent>(npc).ActiveHandEntity, Is.EqualTo(injector));
            if (interrupt)
                Assert.That(hands.TryDrop(npc, injector), Is.True);

            Assert.That(supplies.TryUse(npc, plan), Is.EqualTo(!interrupt));
            supplies.PutAway(npc, plan);
            Assert.That((float) dose!.Volume, Is.EqualTo(interrupt ? 4 : 0));
            Assert.That((float) (blood.Volume - before), Is.EqualTo(interrupt ? 0 : 4));
            Assert.That(storage.Container.Contains(injector), Is.EqualTo(!interrupt));
            Assert.That(wield.Wielded, Is.True);
            Assert.That(entities.GetComponent<HandsComponent>(npc).ActiveHandEntity, Is.EqualTo(grip.Gun));

            // Once the short retry delay is over, only an actual injection should delay the next dose.
            config.RetryAfter = TimeSpan.Zero;
            var spare = entities.SpawnAttachedTo("N14Stimpak", map.GridCoords);
            Assert.That(server.System<SharedStorageSystem>().Insert(belt.Value, spare, out _), Is.True);
            Assert.That(supplies.TryPlan(npc, out _), Is.EqualTo(interrupt));
            config.NextHeal = TimeSpan.Zero;
            Assert.That(supplies.TryPlan(npc, out var next), Is.True);
            Assert.That(next.Item, Is.EqualTo(spare));
        });
        await pair.CleanReturnAsync();
    }

    private static StorageComponent ClearSupplies(IEntityManager entities, EntityUid belt)
    {
        var storage = entities.GetComponent<StorageComponent>(belt);
        foreach (var item in storage.Container.ContainedEntities.ToArray())
        {
            if (entities.HasComponent<HyposprayComponent>(item) ||
                entities.HasComponent<OnUseTimerTriggerComponent>(item))
                entities.DeleteEntity(item);
        }

        return storage;
    }

    [Test]
    public async Task WaitForThrowWindow()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.EntMan;
        var supplies = server.System<NPCCombatSuppliesSystem>();
        await server.WaitAssertion(() =>
        {
            var npc = entities.SpawnAttachedTo("N14MobRaiderPsychoRanged", map.GridCoords);
            var config = entities.GetComponent<NPCCombatSuppliesComponent>(npc);
            var combat = entities.EnsureComponent<NPCRangedCombatComponent>(npc);
            var target = entities.SpawnAttachedTo("MobHuman", map.GridCoords.Offset(new Vector2(7, 0)));
            combat.Target = target;
            combat.TargetInLOS = true;
            var ally = entities.SpawnAttachedTo("MobHuman", map.GridCoords.Offset(new Vector2(6, 1)));
            server.System<NpcFactionSystem>().AddFaction(ally, "Raider");

            Assert.That(server.System<InventorySystem>().TryGetSlotEntity(npc, "belt", out var belt), Is.True);
            var storage = ClearSupplies(entities, belt!.Value);

            var grenade = entities.SpawnAttachedTo("N14TinNade", map.GridCoords);
            Assert.That(server.System<SharedStorageSystem>().Insert(belt.Value, grenade, out _), Is.True);
            combat.ShootAccumulator = config.ThrowAfter - 0.1f;
            Assert.That(supplies.TryPlan(npc, out _), Is.False);
            Assert.That(config.RetryThrowAfter, Is.EqualTo(TimeSpan.Zero));
            Assert.That(storage.Container.Contains(grenade), Is.True);

            combat.ShootAccumulator = config.ThrowAfter;
            combat.Target = entities.SpawnAttachedTo("MobHuman", map.GridCoords.Offset(new Vector2(4, 0)));
            Assert.That(supplies.TryPlan(npc, out _), Is.False);
            Assert.That(config.RetryThrowAfter, Is.EqualTo(TimeSpan.Zero));

            combat.Target = target;
            Assert.That(supplies.TryPlan(npc, out _), Is.False);
            Assert.That(config.RetryThrowAfter, Is.GreaterThan(TimeSpan.Zero));
            Assert.That(config.ThrowRange, Is.Null);

            entities.DeleteEntity(ally);
            config.RetryThrowAfter = TimeSpan.Zero;
            Assert.That(supplies.TryPlan(npc, out var plan), Is.True);
            Assert.That(supplies.TryDraw(npc, plan, out var delay), Is.True);
            Assert.That(delay, Is.EqualTo(config.GrenadeDrawTime));
            supplies.PutAway(npc, plan);
            Assert.That(storage.Container.Contains(grenade), Is.True);
            Assert.That(entities.HasComponent<ActiveTimerTriggerComponent>(grenade), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase("N14TinNade")]
    [TestCase("N14TinNade", true)]
    [TestCase("N14TinNade", false, 9f)]
    [TestCase("N14TinNade", false, 7f, "N14RaiderHunterGear_Sniper308PipeRifle")]
    [TestCase("N14TinNade", false, 9f, "N14RaiderHunterGear_Sniper308PipeRifle")]
    [TestCase("N14Psycho")]
    public async Task UseInCombat(string itemId, bool allyArrives = false, float distance = 7f,
        string gear = "N14RaiderHunterGear_SniperHunting")
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.EntMan;
        var solutions = server.System<SharedSolutionContainerSystem>();
        EntityUid npc = default, gun = default, supply = default, player = default;
        var grenade = itemId == "N14TinNade";
        var drawn = false;
        var finished = false;
        await server.WaitAssertion(() =>
        {
            server.System<Content.Server.Gravity.GravitySystem>().EnableGravity(map.Grid.Owner);
            var maps = server.System<SharedMapSystem>();
            for (var x = 0; x < 20; x++)
            for (var y = 0; y < 13; y++)
                maps.SetTile(map.Grid, new Vector2i(x, y), map.Tile.Tile);

            player = entities.SpawnAttachedTo("MobHuman", new EntityCoordinates(map.Grid.Owner, 13.5f, 6.5f));
            server.PlayerMan.SetAttachedEntity(pair.Player!, player);
            server.System<SharedGodmodeSystem>().EnableGodmode(player);
            npc = entities.CreateEntityUninitialized("N14MobRaiderHunter",
                new EntityCoordinates(map.Grid.Owner, 13.5f - distance, 6.5f));
            entities.GetComponent<LoadoutComponent>(npc).StartingGear = [gear];
            entities.InitializeAndStartEntity(npc, doMapInit: true);
            Assert.That(server.System<GunSystem>().TryGetGun(npc, out gun, out _), Is.True);
            Assert.That(server.System<InventorySystem>().TryGetSlotEntity(npc, "belt", out var belt), Is.True);
            ClearSupplies(entities, belt!.Value);

            supply = entities.SpawnAttachedTo(itemId, map.GridCoords);
            if (grenade)
                entities.GetComponent<OnUseTimerTriggerComponent>(supply).Delay = 3f;
            Assert.That(server.System<SharedStorageSystem>().Insert(belt.Value, supply, out _), Is.True);
        });

        for (var i = 0; i < pair.SecondsToTicks(12f) && !finished; i += 3)
        {
            await pair.RunTicksSync(3);
            await server.WaitAssertion(() =>
            {
                var hands = entities.GetComponent<HandsComponent>(npc);
                if (hands.ActiveHandEntity == supply)
                {
                    if (allyArrives && !drawn)
                    {
                        var ally = entities.SpawnAttachedTo("MobHuman",
                            new EntityCoordinates(map.Grid.Owner, 13.5f, 8.5f));
                        server.System<NpcFactionSystem>().AddFaction(ally, "Raider");
                    }

                    drawn = true;
                    Assert.That(entities.HasComponent<NPCRangedCombatComponent>(npc), Is.False);
                    Assert.That(entities.GetComponent<WieldableComponent>(gun).Wielded, Is.False);
                    Assert.That(server.System<SharedHandsSystem>().IsHolding(npc, gun, out _), Is.True);
                }
                finished = drawn && hands.ActiveHandEntity == gun;
            });
        }

        Assert.That(drawn, Is.True);
        Assert.That(finished, Is.True);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.GetComponent<HandsComponent>(npc).ActiveHandEntity, Is.EqualTo(gun));
            Assert.That(entities.GetComponent<WieldableComponent>(gun).Wielded, Is.True);
            if (allyArrives)
            {
                Assert.That(entities.HasComponent<ActiveTimerTriggerComponent>(supply), Is.False);
                Assert.That(server.System<InventorySystem>().TryGetSlotEntity(npc, "belt", out var belt), Is.True);
                Assert.That(entities.GetComponent<StorageComponent>(belt!.Value).Container.Contains(supply), Is.True);
            }
            else if (grenade)
            {
                Assert.That(entities.GetComponent<ActiveTimerTriggerComponent>(supply).User, Is.EqualTo(npc));
                Assert.That(entities.HasComponent<ThrownItemComponent>(supply), Is.True);
                Assert.That(server.System<SharedHandsSystem>().IsHolding(npc, supply, out _), Is.False);
            }
            else
            {
                Assert.That(solutions.TryGetSolution(supply, "pen", out _, out var dose), Is.True);
                Assert.That((float) dose!.Volume, Is.Zero);
            }
        });
        await server.WaitPost(() => server.System<Content.Server.NPC.Systems.NPCSystem>().SleepNPC(npc));
        if (grenade && !allyArrives)
        {
            // Check where the grenade ends up after sliding, before the fuse expires.
            await pair.RunSeconds(2.5f);
            await server.WaitAssertion(() =>
            {
                var transform = server.System<SharedTransformSystem>();
                var offset = transform.GetWorldPosition(supply) - transform.GetWorldPosition(player);
                Assert.That(entities.HasComponent<ActiveTimerTriggerComponent>(supply), Is.True);
                Assert.That(offset.Length(), Is.LessThan(1f), $"Grenade offset: {offset}");
            });
        }

        await pair.RunSeconds(2f);
        if (grenade && !allyArrives)
            await server.WaitAssertion(() => Assert.That(entities.EntityExists(supply), Is.False));

        await server.WaitPost(() => server.PlayerMan.SetAttachedEntity(pair.Player!, null));
        await pair.RunTicksSync(3);
        await pair.CleanReturnAsync();
    }
}
