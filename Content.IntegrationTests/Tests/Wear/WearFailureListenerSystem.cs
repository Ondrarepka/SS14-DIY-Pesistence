using Content.Server.Wear.Components;
using Content.Server.Wear.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Reflection;

namespace Content.IntegrationTests.Tests.Wear;

/// <summary>
/// Test-only system that counts <see cref="MachineWearFailureEvent"/> occurrences, for asserting
/// on failure rolls in <see cref="WearAccumulationTest"/>.
/// </summary>
[Reflect(false)]
public sealed class WearFailureListenerSystem : EntitySystem
{
    public int FailureCount;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<WearComponent, MachineWearFailureEvent>(OnFailure);
    }

    private void OnFailure(EntityUid uid, WearComponent component, ref MachineWearFailureEvent args)
    {
        FailureCount++;
    }
}
