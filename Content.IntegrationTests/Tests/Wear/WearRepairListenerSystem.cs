using Content.Server.Wear.Components;
using Content.Server.Wear.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Reflection;

namespace Content.IntegrationTests.Tests.Wear;

/// <summary>
/// Test-only system that counts <see cref="MachineWearRepairedEvent"/> occurrences, for asserting
/// on repair completions in <see cref="WearRepairTest"/>.
/// </summary>
[Reflect(false)]
public sealed class WearRepairListenerSystem : EntitySystem
{
    public int RepairCount;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<WearComponent, MachineWearRepairedEvent>(OnRepaired);
    }

    private void OnRepaired(EntityUid uid, WearComponent component, ref MachineWearRepairedEvent args)
    {
        RepairCount++;
    }
}
