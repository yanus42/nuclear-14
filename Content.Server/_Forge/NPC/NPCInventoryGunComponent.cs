namespace Content.Server._Forge.NPC;

/// <summary>Use a held gun and reload it from the NPC's inventory.</summary>
[RegisterComponent]
public sealed partial class NPCInventoryGunComponent : Component
{
    [DataField] public TimeSpan ReloadTime = TimeSpan.FromSeconds(2);

    [DataField] public TimeSpan RoundInsertTime = TimeSpan.FromSeconds(0.6);

    /// <summary>Limit the shooter's cadence without changing the item a player can loot.</summary>
    [DataField] public float FireRate = 3f;

    /// <summary>One keeps the normal cadence. Larger values group shots into bursts.</summary>
    [DataField] public int ShotsPerBurst = 1;

    /// <summary>Minimum time between the last shot of a burst and the next burst.</summary>
    [DataField] public TimeSpan BurstCooldown = TimeSpan.FromSeconds(0.45);

    [ViewVariables] public TimeSpan NextShot;
    [ViewVariables] public int BurstShots;
    internal EntityUid BurstTarget;
}
