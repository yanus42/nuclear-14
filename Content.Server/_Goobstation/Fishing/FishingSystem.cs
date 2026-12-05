// SPDX-FileCopyrightText: 2025 Aidenkrz <aiden@djkraz.com>
// SPDX-FileCopyrightText: 2025 Aviu00 <93730715+Aviu00@users.noreply.github.com>
// SPDX-FileCopyrightText: 2025 Aviu00 <aviu00@protonmail.com>
// SPDX-FileCopyrightText: 2025 GoobBot <uristmchands@proton.me>
// SPDX-FileCopyrightText: 2025 Rouden <149893554+Roudenn@users.noreply.github.com>
// SPDX-FileCopyrightText: 2025 Roudenn <romabond091@gmail.com>
//
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using System.Numerics;
using Content.Goobstation.Shared.Fishing.Components;
using Content.Goobstation.Shared.Fishing.Systems;
using Content.Shared.Interaction.Events;
using Content.Shared.Item;
using Content.Shared.Maps;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Physics;
using Content.Shared.Tag;
using Content.Shared.Throwing;
using Robust.Server.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Events;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Goobstation.Server.Fishing;

public sealed class FishingSystem : SharedFishingSystem
{
    [Dependency] private readonly IComponentFactory _compFactory = default!;
    [Dependency] private readonly IPrototypeManager _proto = default!;
    [Dependency] private readonly IRobustRandom _random = default!;
    [Dependency] private readonly PhysicsSystem _physics = default!;
    [Dependency] private readonly ITileDefinitionManager _tiles = default!;
    [Dependency] private readonly TagSystem _tags = default!;

    // #Forge-Change: Open-water casts use the same loot and bite timing as Corvax fishing spots.
    private static readonly EntProtoId<FishingSpotComponent> OpenWaterSpot = "N14FishingSpot";
    private static readonly ProtoId<TagPrototype> FishableWater = "FishableWater";

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<FishingLureComponent, StartCollideEvent>(OnFloatCollide);
        SubscribeLocalEvent<FishingLureComponent, LandEvent>(OnFloatLand); // #Forge-Change
        SubscribeLocalEvent<FishingRodComponent, UseInHandEvent>(OnFishingInteract);
    }

    // #Forge-Change-Start: Both landing in water and hitting a mapped spot start the same cast.
    private void OnFloatCollide(Entity<FishingLureComponent> lure, ref StartCollideEvent args)
    {
        if (lure.Comp.AttachedEntity != null || ActiveFishSpotQuery.HasComp(lure))
            return;

        var target = args.OtherEntity;
        if (FishSpotQuery.TryComp(target, out var settings))
        {
            FishAtMappedSpot(lure, (target, settings));
            return;
        }

        if (args.OtherBody.BodyType != BodyType.Static)
            AttachLure(lure, target);
    }

    private void OnFloatLand(Entity<FishingLureComponent> lure, ref LandEvent args)
    {
        if (lure.Comp.AttachedEntity != null || ActiveFishSpotQuery.HasComp(lure) ||
            !FishRodQuery.TryComp(lure.Comp.FishingRod, out var rod) || rod.FishingLure != lure.Owner)
            return;

        var xform = Transform(lure);
        if (!TryFindFishingSurface(xform.Coordinates, out var tile, out var mappedSpot))
            return;

        // Open-water lures are anchored to the grid. Mapped lures are children of their spot.
        if (Comp<MapGridComponent>(tile.GridUid).GetAnchoredEntities(tile.GridIndices).Any(entity => ActiveFishSpotQuery.HasComp(entity)))
            return;

        if (mappedSpot is { } spot)
        {
            FishAtMappedSpot(lure, spot);
            return;
        }

        if (!_proto.Index(OpenWaterSpot).TryGetComponent(out FishingSpotComponent? settings, _compFactory) ||
            !Xform.AnchorEntity((lure.Owner, xform)))
            return;

        RemComp<ItemComponent>(lure);
        RemComp<PullableComponent>(lure);
        StartFishing(lure, settings);
    }

    private bool TryFindFishingSurface(EntityCoordinates coordinates, out TileRef tile, out Entity<FishingSpotComponent>? spot)
    {
        spot = null;
        tile = default;
        if (!coordinates.TryGetTileRef(out var tileRef) || !TryComp(tileRef.Value.GridUid, out MapGridComponent? grid))
            return false;

        tile = tileRef.Value;
        var water = tile.GetContentTileDefinition(_tiles).Fishable;
        foreach (var anchored in grid.GetAnchoredEntities(tile.GridIndices))
        {
            if (FishSpotQuery.TryComp(anchored, out var settings))
                spot = (anchored, settings);
            else if (_tags.HasTag(anchored, FishableWater))
                water = true;
        }

        return water || spot.HasValue;
    }

    private void FishAtMappedSpot(Entity<FishingLureComponent> lure, Entity<FishingSpotComponent> spot)
    {
        var children = Transform(spot).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (ActiveFishSpotQuery.HasComp(child))
                return;
        }

        AttachLure(lure, spot);
        StartFishing(lure, spot.Comp);
    }

    private void StartFishing(EntityUid lure, FishingSpotComponent settings)
    {
        var random = new Random(_random.Next());
        var fish = settings.FishList.GetSpawns(random, EntityManager, _proto).First();
        _proto.Index(fish).TryGetComponent(out FishComponent? fishComp, _compFactory);

        var activeSpot = EnsureComp<ActiveFishingSpotComponent>(lure);
        activeSpot.Fish = fish;
        activeSpot.FishDifficulty = fishComp?.FishDifficulty ?? FishComponent.DefaultDifficulty;

        var delay = settings.FishDefaultTimer + _random.NextFloat(-settings.FishTimerVariety, settings.FishTimerVariety);
        activeSpot.FishingStartTime = Timing.CurTime + TimeSpan.FromSeconds(delay);
        Dirty(lure, activeSpot);
    }
    // #Forge-Change-End

    private void OnFishingInteract(EntityUid uid, FishingRodComponent component, UseInHandEvent args)
    {
        if (!FisherQuery.TryComp(args.User, out var fisherComp) || fisherComp.TotalProgress == null || args.Handled || !Timing.IsFirstTimePredicted)
            return;

        fisherComp.TotalProgress += fisherComp.ProgressPerUse * component.Efficiency;
        Dirty(args.User, fisherComp);

        args.Handled = true;
    }

    private void AttachLure(Entity<FishingLureComponent> ent, EntityUid attachedEnt) // #Forge-Change
    {
        var spotPosition = Xform.GetWorldPosition(attachedEnt);
        Xform.SetWorldPosition(ent, spotPosition);
        Xform.SetParent(ent, attachedEnt);
        _physics.SetLinearVelocity(ent, Vector2.Zero);
        _physics.SetAngularVelocity(ent, 0f);
        ent.Comp.AttachedEntity = attachedEnt;
        Dirty(ent); // #Forge-Change: Replicate attachments outside fishing spots as well.
        RemComp<ItemComponent>(ent);
        RemComp<PullableComponent>(ent);
    }

    protected override void SetupFishingFloat(Entity<FishingRodComponent> fishingRod, EntityUid player, EntityCoordinates target)
    {
        var (uid, component) = fishingRod;
        var targetCoords = Xform.ToMapCoordinates(target);
        var playerCoords = Xform.GetMapCoordinates(Transform(player));

        var fishFloat = Spawn(component.FloatPrototype, playerCoords);
        component.FishingLure = fishFloat;
        Dirty(uid, component);

        var direction = targetCoords.Position - playerCoords.Position;
        if (direction == Vector2.Zero)
            direction = Vector2.UnitX; // Keep a valid direction when targeting the caster.

        // #Forge-Change: The landing handler needs the rod before the throw starts.
        var fishLureComp = EnsureComp<FishingLureComponent>(fishFloat);
        fishLureComp.FishingRod = uid;
        Dirty(fishFloat, fishLureComp);

        var visuals = EnsureComp<JointVisualsComponent>(fishFloat);
        visuals.Sprite = component.RopeSprite;
        visuals.OffsetA = component.RopeLureOffset;
        visuals.OffsetB = component.RopeUserOffset;
        visuals.Target = uid;

        // #Forge-Change: A water cast lands near the cursor instead of sliding there after landing.
        // Slow short casts enough to keep them airborne until they reach the target tile.
        var waterCast = TryFindFishingSurface(target, out _, out _);
        var speed = waterCast ? Math.Min(15f, direction.Length() / (2f * ThrowingSystem.MinFlyTime)) : 15f;
        Throwing.TryThrow(fishFloat, direction, speed, player, 2f, compensateFriction: !waterCast);
    }

    protected override void ThrowFishReward(EntProtoId fishId, EntityUid fishSpot, EntityUid target)
    {
        var position = Transform(fishSpot).Coordinates;
        var fish = Spawn(fishId, position);
        var direction = Xform.GetWorldPosition(target) - Xform.GetWorldPosition(fish);
        var length = direction.Length();
        if (length == 0f) // #Forge-Change: Leave the catch in place if the caster stands on the lure.
            return;

        var distance = Math.Clamp(length, 0.5f, 15f);
        direction *= distance / length;

        Throwing.TryThrow(fish, direction, 7f);
    }

    protected override void CalculateFightingTimings(Entity<ActiveFisherComponent> fisher, ActiveFishingSpotComponent activeSpotComp)
    {
        if (Timing.CurTime < fisher.Comp.NextStruggle)
            return;

        fisher.Comp.NextStruggle = Timing.CurTime + TimeSpan.FromSeconds(_random.NextFloat(0.06f, 0.18f));
        fisher.Comp.TotalProgress -= activeSpotComp.FishDifficulty;
        Dirty(fisher);
    }
}
