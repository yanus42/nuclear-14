using System.Threading;
using System.Threading.Tasks;
using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Robust.Shared.Timing;

namespace Content.Server._Forge.NPC;

public sealed partial class NPCUseSupplyOperator : HTNOperator
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;

    private const string SupplyKey = "CombatSupply";
    private const string ReadyKey = "SupplyReadyAt";

    public override Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(
        NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var valid = _entities.System<NPCCombatSuppliesSystem>().TryPlan(uid, out var plan);
        Dictionary<string, object>? effects = valid ? new() { [SupplyKey] = plan } : null;
        return Task.FromResult((valid, effects));
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var plan = blackboard.GetValue<SupplyPlan>(SupplyKey);
        if (_entities.System<NPCCombatSuppliesSystem>().TryDraw(uid, plan, out var delay))
            blackboard.SetValue(ReadyKey, _timing.CurTime + delay);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var plan = blackboard.GetValue<SupplyPlan>(SupplyKey);
        var supplies = _entities.System<NPCCombatSuppliesSystem>();
        if (!blackboard.TryGetValue<TimeSpan>(ReadyKey, out var ready, _entities) || !supplies.IsHolding(uid, plan))
            return HTNOperatorStatus.Failed;

        if (_timing.CurTime < ready)
            return HTNOperatorStatus.Continuing;

        return supplies.TryUse(uid, plan) ? HTNOperatorStatus.Finished : HTNOperatorStatus.Failed;
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (blackboard.TryGetValue<TimeSpan>(ReadyKey, out _, _entities))
            _entities.System<NPCCombatSuppliesSystem>().PutAway(uid, blackboard.GetValue<SupplyPlan>(SupplyKey));

        blackboard.Remove<SupplyPlan>(SupplyKey);
        blackboard.Remove<TimeSpan>(ReadyKey);
    }
}
