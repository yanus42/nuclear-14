using Content.Shared.Weapons.Ranged.Components;

namespace Content.Shared.Weapons.Ranged.Systems;

public abstract partial class SharedGunSystem
{
    public bool NeedsChambering(EntityUid gun)
    {
        return TryComp<ChamberMagazineAmmoProviderComponent>(gun, out var chamber) &&
            _slots.TryGetSlot(gun, ChamberSlot, out var slot) &&
            (chamber.BoltClosed == false || !slot.HasItem);
    }

    // Use the rack action directly. Using a two-handed gun in hand can toggle its grip instead.
    public bool EnsureChambered(EntityUid gun, EntityUid user)
    {
        if (!NeedsChambering(gun))
            return true;

        UseChambered(gun, Comp<ChamberMagazineAmmoProviderComponent>(gun), user);
        return !NeedsChambering(gun);
    }
}
