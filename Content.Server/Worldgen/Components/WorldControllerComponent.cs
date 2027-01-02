using Content.Server.Worldgen.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom.Prototype;

namespace Content.Server.Worldgen.Components;

/// <summary>
///     This is used for controlling overall world loading, containing an index of all chunks in the map.
/// </summary>
[RegisterComponent]
[Access(typeof(WorldControllerSystem))]
public sealed partial class WorldControllerComponent : Component
{
    /// <summary>
    ///     The prototype to use for chunks on this world map.
    /// </summary>
    [DataField("chunkProto")]
    public string ChunkProto = "WorldChunk";

    /// <summary>
    ///     An index of chunks owned by the controller.
    /// </summary>
    [DataField("chunks")] public Dictionary<Vector2i, EntityUid> Chunks = new();

    /// <summary>
    ///     The total number of gatherable ore entities ever spawned in each chunk, across every load.
    /// </summary>
    [DataField("chunkOreBaseline")] public Dictionary<Vector2i, int> ChunkOreBaseline = new();

    /// <summary>
    ///     The number of gatherable ore entities still standing in each chunk, summed across every unload
    ///     of that chunk (so it accumulates rather than reflecting only the most recent unload).
    /// </summary>
    [DataField("chunkOreRemaining")] public Dictionary<Vector2i, int> ChunkOreRemaining = new();
}

