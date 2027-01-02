using Content.Shared.DoAfter;
using Robust.Shared.Serialization;

namespace Content.Shared.Wear;

/// <summary>
/// DoAfter event used to gate the station-equipment wear repair interaction behind a timed tool use.
/// Lives in Content.Shared (rather than alongside WearSystem in Content.Server) because DoAfterEvent
/// subtypes must be NetSerializable, which requires the declaring type to be in a non-server assembly.
/// </summary>
[Serializable, NetSerializable]
public sealed partial class WearRepairDoAfterEvent : SimpleDoAfterEvent;
