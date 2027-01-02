#nullable enable annotations
using Content.IntegrationTests.Fixtures;
using Content.Server.Wear.Components;
using Content.Server.Wear.Systems;
using Content.Shared.DoAfter;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Interaction.Components;
using Content.Shared.Item.ItemToggle;
using Content.Shared.Stacks;
using Content.Shared.Tools.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests.Wear;

[TestFixture]
[TestOf(typeof(WearComponent))]
public sealed class WearRepairTest : GameTest
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  parent: Welder
  id: WearTestWelder
  components:
  - type: Solution
    solution:
      maxVol: 5
      reagents:
      - ReagentId: WeldingFuel
        Quantity: 5
";

    private EntityUid SetUpUserWithWelderAndSteel(int steelCount)
    {
        var hands = Server.System<SharedHandsSystem>();
        var itemToggle = Server.System<ItemToggleSystem>();
        var stackSystem = Server.System<SharedStackSystem>();

        var user = SSpawn(null);
        SEntMan.EnsureComponent<HandsComponent>(user);
        SEntMan.EnsureComponent<ComplexInteractionComponent>(user);
        SEntMan.EnsureComponent<DoAfterComponent>(user);
        hands.AddHand(user, "left", HandLocation.Left);
        hands.AddHand(user, "right", HandLocation.Right);

        var welder = SSpawn("WearTestWelder");
        Assert.That(hands.TryPickupAnyHand(user, welder));
        Assert.That(itemToggle.TryActivate(welder, user));

        if (steelCount > 0)
        {
            var steel = SSpawn("SheetSteel1");
            stackSystem.SetCount((Entity<StackComponent?>)steel, steelCount);
            Assert.That(hands.TryPickupAnyHand(user, steel));
        }

        return user;
    }

    private EntityUid FindHeldWelder(EntityUid user)
    {
        var hands = Server.System<SharedHandsSystem>();
        EntityUid? welder = null;
        foreach (var held in hands.EnumerateHeld(user))
        {
            if (SEntMan.HasComponent<WelderComponent>(held))
                welder = held;
        }

        Assert.That(welder, Is.Not.Null);
        return welder!.Value;
    }

    /// <summary>
    /// Raises InteractUsingEvent (welder on target) and returns the resulting Handled value.
    /// </summary>
    private bool RaiseWelderInteraction(EntityUid user, EntityUid target)
    {
        var welder = FindHeldWelder(user);
        var ev = new InteractUsingEvent(user, welder, target, SEntMan.GetComponent<TransformComponent>(target).Coordinates);
        SEntMan.EventBus.RaiseLocalEvent(target, ev);
        return ev.Handled;
    }

    [Test]
    public async Task Repair_WithToolAndMaterial_ResetsWearAndFiresRepairedEvent()
    {
        var listener = Server.System<WearRepairListenerSystem>();
        listener.RepairCount = 0;

        EntityUid user = default;
        EntityUid machine = default;
        WearComponent comp = null!;
        StackComponent steelComp = null!;
        EntityUid steel = default;

        await Server.WaitAssertion(() =>
        {
            user = SetUpUserWithWelderAndSteel(steelCount: 5);

            machine = SSpawn(null);
            comp = SEntMan.AddComponent<WearComponent>(machine);
            comp.Wear = 0.8f;
            comp.IsFailed = true;
            comp.RepairDoAfterDelay = 0.1f;

            var hands = Server.System<SharedHandsSystem>();
            foreach (var held in hands.EnumerateHeld(user))
            {
                if (SEntMan.TryGetComponent<StackComponent>(held, out var sc))
                {
                    steel = held;
                    steelComp = sc;
                }
            }

            Assert.That(RaiseWelderInteraction(user, machine), Is.True, "Expected the repair interaction to start a DoAfter.");
        });

        await Server.WaitRunTicks(30);

        await Server.WaitAssertion(() =>
        {
            Assert.That(comp.Wear, Is.EqualTo(0f));
            Assert.That(comp.IsFailed, Is.False);
            Assert.That(steelComp.Count, Is.EqualTo(5 - comp.RepairMaterialAmount));
            Assert.That(listener.RepairCount, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Repair_WithoutEnoughMaterial_FailsWithoutConsumingOrResettingAnything()
    {
        var listener = Server.System<WearRepairListenerSystem>();
        listener.RepairCount = 0;

        EntityUid user = default;
        EntityUid machine = default;
        WearComponent comp = null!;

        await Server.WaitAssertion(() =>
        {
            user = SetUpUserWithWelderAndSteel(steelCount: 0);

            machine = SSpawn(null);
            comp = SEntMan.AddComponent<WearComponent>(machine);
            comp.Wear = 0.8f;
            comp.IsFailed = true;
            comp.RepairDoAfterDelay = 0.1f;

            // Either the interaction is refused outright, or a DoAfter starts and no-ops on completion.
            RaiseWelderInteraction(user, machine);
        });

        await Server.WaitRunTicks(30);

        await Server.WaitAssertion(() =>
        {
            Assert.That(comp.Wear, Is.EqualTo(0.8f));
            Assert.That(comp.IsFailed, Is.True);
            Assert.That(listener.RepairCount, Is.EqualTo(0));
        });
    }

    [Test]
    public async Task Repair_AtLowWearBeforeAnyTelegraphing_StillWorks()
    {
        EntityUid user = default;
        EntityUid machine = default;
        WearComponent comp = null!;

        await Server.WaitAssertion(() =>
        {
            user = SetUpUserWithWelderAndSteel(steelCount: 5);

            machine = SSpawn(null);
            comp = SEntMan.AddComponent<WearComponent>(machine);
            comp.Wear = 0.1f;
            comp.IsFailed = false;
            comp.RepairDoAfterDelay = 0.1f;

            Assert.That(RaiseWelderInteraction(user, machine), Is.True, "Expected the repair interaction to start a DoAfter.");
        });

        await Server.WaitRunTicks(30);

        await Server.WaitAssertion(() =>
        {
            Assert.That(comp.Wear, Is.EqualTo(0f));
        });
    }

    [Test]
    public async Task NonRepairTool_OnWornMachine_DoesNotHandleInteraction()
    {
        // Final review finding I6: using any non-repair-tool item (screwdriver, crowbar, ID, ...) on a
        // worn machine must not be treated as a repair attempt at all - it shouldn't claim the
        // interaction (which would otherwise block other systems from handling the same click) or
        // touch wear.
        await Server.WaitAssertion(() =>
        {
            var hands = Server.System<SharedHandsSystem>();
            var user = SSpawn(null);
            SEntMan.EnsureComponent<HandsComponent>(user);
            hands.AddHand(user, "left", HandLocation.Left);
            var screwdriver = SSpawn("Screwdriver");
            Assert.That(hands.TryPickupAnyHand(user, screwdriver));

            var machine = SSpawn(null);
            var comp = SEntMan.AddComponent<WearComponent>(machine);
            comp.Wear = 0.5f;

            var ev = new InteractUsingEvent(user, screwdriver, machine, SEntMan.GetComponent<TransformComponent>(machine).Coordinates);
            SEntMan.EventBus.RaiseLocalEvent(machine, ev);

            Assert.That(ev.Handled, Is.False);
            Assert.That(comp.Wear, Is.EqualTo(0.5f));
        });
    }

    [Test]
    public async Task WelderOnWornWeldableMachine_RepairsInsteadOfWelding()
    {
        // Final review finding I7: WearSystem's repair handler and WeldableSystem's weld handler both
        // subscribe to InteractUsingEvent on a shared tool (the welder), with no declared order between
        // them that would otherwise be purely incidental. Assert the declared order (repair first)
        // actually holds: a welder click on a worn, weldable machine repairs it instead of welding it.
        EntityUid machine = default;
        WearComponent comp = null!;
        WeldableComponent weldable = null!;

        await Server.WaitAssertion(() =>
        {
            var user = SetUpUserWithWelderAndSteel(steelCount: 5);

            machine = SSpawn(null);
            comp = SEntMan.AddComponent<WearComponent>(machine);
            comp.Wear = 0.5f;
            comp.RepairDoAfterDelay = 0.1f;
            weldable = SEntMan.AddComponent<WeldableComponent>(machine);

            Assert.That(RaiseWelderInteraction(user, machine), Is.True, "Expected the repair interaction to claim the welder click.");
            Assert.That(weldable.IsWelded, Is.False);
        });

        await Server.WaitRunTicks(30);

        await Server.WaitAssertion(() =>
        {
            Assert.That(comp.Wear, Is.EqualTo(0f));
            Assert.That(weldable.IsWelded, Is.False);
        });
    }
}
