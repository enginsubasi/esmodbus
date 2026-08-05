using EsModbus.Core.Engine;
using EsModbus.Core.Values;

namespace EsModbus.Core.Historian;

/// <summary>
/// The archive seam. Phase 1 ships a CSV implementation; substituting SQLite
/// later requires no change above this interface.
/// </summary>
public interface IHistorian : IDisposable
{
    void Record(TagKey key, TagSample sample);

    void Flush();
}
