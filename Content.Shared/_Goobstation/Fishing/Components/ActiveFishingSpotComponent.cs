// SPDX-FileCopyrightText: 2025 GoobBot <uristmchands@proton.me>
// SPDX-FileCopyrightText: 2025 Roudenn <romabond091@gmail.com>
//
// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Goobstation.Shared.Fishing.Components;

/// <summary>
/// Tracks the catch and bite time on the lure until the cast ends.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class ActiveFishingSpotComponent : Component
{
    // #Forge-Change: The component owner is the lure.
    [DataField, AutoNetworkedField]
    public TimeSpan? FishingStartTime;

    /// <summary>
    /// Whether the fish has bitten and can be reeled in.
    /// </summary>
    [DataField, AutoNetworkedField]
    public bool IsActive;

    [DataField, AutoNetworkedField]
    public float FishDifficulty;

    /// <summary>
    /// Fish that we're currently trying to catch
    /// </summary>
    [DataField]
    public EntProtoId? Fish; // The server selects and spawns the catch.
}
