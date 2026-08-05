namespace EsModbus.Core.Diagnostics;

public readonly record struct StatsSnapshot(
    long Transactions,
    long Successes,
    long Timeouts,
    long CrcErrors,
    long ExceptionResponses,
    long FramingErrors)
{
    public double SuccessRate => Transactions == 0 ? 0.0 : (double)Successes / Transactions;
}

/// <summary>
/// Per-channel and per-slave transaction counters. Written by the worker thread,
/// read by the UI thread. Phase 4's diagnosis views read nothing else.
/// </summary>
public sealed class ChannelStats
{
    private sealed class Counters
    {
        public long Transactions;
        public long Successes;
        public long Timeouts;
        public long CrcErrors;
        public long ExceptionResponses;
        public long FramingErrors;

        public StatsSnapshot Snapshot() => new(
            Transactions, Successes, Timeouts, CrcErrors, ExceptionResponses, FramingErrors);
    }

    private readonly object gate = new();
    private readonly Counters channel = new();
    private readonly Dictionary<byte, Counters> perSlave = [];

    public StatsSnapshot Channel
    {
        get
        {
            lock (gate)
            {
                return channel.Snapshot();
            }
        }
    }

    public void RecordSuccess(byte slaveId) => Record(slaveId, c => c.Successes++);

    public void RecordTimeout(byte slaveId) => Record(slaveId, c => c.Timeouts++);

    public void RecordCrcError(byte slaveId) => Record(slaveId, c => c.CrcErrors++);

    public void RecordExceptionResponse(byte slaveId) => Record(slaveId, c => c.ExceptionResponses++);

    public void RecordFramingError(byte slaveId) => Record(slaveId, c => c.FramingErrors++);

    public IReadOnlyDictionary<byte, StatsSnapshot> PerSlave()
    {
        lock (gate)
        {
            return perSlave.ToDictionary(pair => pair.Key, pair => pair.Value.Snapshot());
        }
    }

    public void Reset()
    {
        lock (gate)
        {
            channel.Transactions = 0;
            channel.Successes = 0;
            channel.Timeouts = 0;
            channel.CrcErrors = 0;
            channel.ExceptionResponses = 0;
            channel.FramingErrors = 0;
            perSlave.Clear();
        }
    }

    private void Record(byte slaveId, Action<Counters> increment)
    {
        lock (gate)
        {
            if (!perSlave.TryGetValue(slaveId, out Counters? slave))
            {
                slave = new Counters();
                perSlave[slaveId] = slave;
            }

            channel.Transactions++;
            slave.Transactions++;
            increment(channel);
            increment(slave);
        }
    }
}
