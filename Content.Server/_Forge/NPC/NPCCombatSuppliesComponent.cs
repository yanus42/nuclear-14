using Robust.Shared.Prototypes;

namespace Content.Server._Forge.NPC;

/// <summary>Use real injectors and timed grenades from a worn belt.</summary>
[RegisterComponent]
public sealed partial class NPCCombatSuppliesComponent : Component
{
    /// <summary>Damage as a fraction of the critical threshold. Zero means use on contact.</summary>
    [DataField] public Dictionary<EntProtoId, float> Injections = new();

    [DataField] public EntProtoId? Grenade;
    [DataField] public string? StashGroup;
    [DataField] public TimeSpan DrawTime = TimeSpan.FromSeconds(1);
    [DataField] public TimeSpan HealCooldown = TimeSpan.FromSeconds(10);
    [DataField] public TimeSpan? GrenadeDrawTime;
    [DataField] public float ThrowAfter = 2.5f;
    [DataField] public float MinThrowDistance = 5f;
    [DataField] public float AllyClearance = 3f;

    [ViewVariables] public TimeSpan RetryAfter;
    [ViewVariables] public TimeSpan NextHeal;
    [ViewVariables] public TimeSpan RetryThrowAfter;
    internal (EntityUid Gun, EntityUid Target, TimeSpan ReadyAt, TimeSpan Expires)? LastShot;

    // Steering hint from the most recent inventory check. Drawing still requires the actual item.
    [ViewVariables] public float? ThrowRange;
}
