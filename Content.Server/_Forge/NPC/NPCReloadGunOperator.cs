using System.Threading;
using System.Threading.Tasks;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Shared._Forge.Weapons.Ranged.Components;
using Robust.Shared.Timing;

namespace Content.Server._Forge.NPC;

public sealed partial class NPCReloadGunOperator : HTNOperator
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;

    private const string ReloadKey = "GunReload";
    private const string ReadyKey = "GunReadyAt";

    public override Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(
        NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var valid = _entities.System<NPCInventoryGunSystem>().TryPlanReload(uid, out var reload);
        Dictionary<string, object>? effects = valid ? new() { [ReloadKey] = reload } : null;
        return Task.FromResult((valid, effects));
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var reload = blackboard.GetValue<GunReload>(ReloadKey);
        if (reload.Kind == GunReloadKind.Unjam)
        {
            // Use the weapon's own interruptible action, including its movement penalty.
            _entities.System<NPCInventoryGunSystem>().TryReload(uid, reload);
            return;
        }

        var gun = _entities.GetComponent<NPCInventoryGunComponent>(uid);
        var delay = reload.Kind switch
        {
            GunReloadKind.Ready => TimeSpan.Zero,
            GunReloadKind.Round => gun.RoundInsertTime,
            _ => gun.ReloadTime,
        };
        blackboard.SetValue(ReadyKey, _timing.CurTime + delay);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var guns = _entities.System<NPCInventoryGunSystem>();
        var reload = blackboard.GetValue<GunReload>(ReloadKey);
        if (reload.Kind == GunReloadKind.Unjam)
        {
            if (_entities.HasComponent<GunUnjammingComponent>(uid))
                return HTNOperatorStatus.Continuing;

            return _entities.TryGetComponent<GunConditionComponent>(reload.Gun, out var condition) && !condition.Jammed
                ? HTNOperatorStatus.Finished
                : HTNOperatorStatus.Failed;
        }

        if (_timing.CurTime < blackboard.GetValue<TimeSpan>(ReadyKey))
            return guns.HasReloadItems(uid, reload) ? HTNOperatorStatus.Continuing : HTNOperatorStatus.Failed;

        if (!guns.TryReload(uid, reload))
            return HTNOperatorStatus.Failed;

        if (reload.Kind != GunReloadKind.Round ||
            !guns.TryPlanReload(uid, out var next, continueLoading: true))
            return HTNOperatorStatus.Finished;

        blackboard.SetValue(ReloadKey, next);
        Startup(blackboard);
        return HTNOperatorStatus.Continuing;
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        blackboard.Remove<GunReload>(ReloadKey);
        blackboard.Remove<TimeSpan>(ReadyKey);
    }
}
