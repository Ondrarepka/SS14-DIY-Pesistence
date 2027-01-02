using Content.Server.Worldgen.Prototypes;
using Content.Shared.Administration;
using Robust.Shared.Console;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Manager;

namespace Content.Server.Administration.Commands;

[AdminCommand(AdminFlags.Mapping)]
public sealed partial class AttachWorldgenCommand : IConsoleCommand
{
    [Dependency] private readonly IEntityManager _entManager = default!;
    [Dependency] private readonly IPrototypeManager _protoManager = default!;
    [Dependency] private readonly ISerializationManager _serManager = default!;

    public string Command => "attachworldgen";
    public string Description => "Attaches the given worldgen config's components to a map, enabling Worldgen chunk generation on it.";
    public string Help => "Usage: attachworldgen <mapId> <worldgenConfigId>";

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length != 2)
        {
            shell.WriteError(Loc.GetString("shell-wrong-arguments-number"));
            return;
        }

        if (!int.TryParse(args[0], out var mapIdRaw))
        {
            shell.WriteError(Loc.GetString("shell-argument-must-be-number"));
            return;
        }

        var mapSystem = _entManager.System<SharedMapSystem>();
        if (!mapSystem.TryGetMap(new MapId(mapIdRaw), out var mapUid))
        {
            shell.WriteError($"No map with id {mapIdRaw} exists.");
            return;
        }

        if (!_protoManager.TryIndex<WorldgenConfigPrototype>(args[1], out var config))
        {
            shell.WriteError($"No worldgenConfig with id {args[1]} exists.");
            return;
        }

        config.Apply(mapUid.Value, _serManager, _entManager);
    }
}
