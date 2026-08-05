using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;

namespace EsModbus.Core.Engine;

/// <summary>A tag and where its data sits inside the enclosing request's window.</summary>
public sealed record PollRequestTag(TagDefinition Tag, int RegisterOffset);

/// <summary>One wire transaction covering a contiguous span of registers or bits.</summary>
public sealed record PollRequest(
    byte SlaveId,
    FunctionCode FunctionCode,
    ushort StartAddress,
    ushort Quantity,
    IReadOnlyList<PollRequestTag> Tags);
