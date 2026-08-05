using EsModbus.Core.Engine;
using EsModbus.Core.Tests.Time;

namespace EsModbus.Core.Tests.Engine;

public class PollSchedulerTests
{
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(60);

    private static (PollScheduler Scheduler, FakeClock Clock) Create()
    {
        var clock = new FakeClock(DateTimeOffset.UnixEpoch);
        return (new PollScheduler(clock, MaxBackoff), clock);
    }

    [Fact]
    public void ANewlyRegisteredKeyIsDueImmediately()
    {
        (PollScheduler scheduler, _) = Create();
        scheduler.Register("a", TimeSpan.FromSeconds(1));

        Assert.Equal(["a"], scheduler.TakeDue());
    }

    [Fact]
    public void TakeDueDoesNotReturnTheSameKeyTwiceWithoutTimePassing()
    {
        (PollScheduler scheduler, _) = Create();
        scheduler.Register("a", TimeSpan.FromSeconds(1));

        scheduler.TakeDue();

        Assert.Empty(scheduler.TakeDue());
    }

    [Fact]
    public void TheKeyIsDueAgainAfterItsInterval()
    {
        (PollScheduler scheduler, FakeClock clock) = Create();
        scheduler.Register("a", TimeSpan.FromSeconds(1));
        scheduler.TakeDue();

        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(["a"], scheduler.TakeDue());
    }

    [Fact]
    public void OnlyDueKeysAreReturned()
    {
        (PollScheduler scheduler, FakeClock clock) = Create();
        scheduler.Register("fast", TimeSpan.FromSeconds(1));
        scheduler.Register("slow", TimeSpan.FromSeconds(10));
        scheduler.TakeDue();

        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(["fast"], scheduler.TakeDue());
    }

    [Fact]
    public void ReportFailureDoublesTheDelayBeforeTheNextPoll()
    {
        (PollScheduler scheduler, FakeClock clock) = Create();
        scheduler.Register("a", TimeSpan.FromSeconds(1));
        scheduler.TakeDue();
        scheduler.ReportFailure("a");

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(scheduler.TakeDue());

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(["a"], scheduler.TakeDue());
    }

    [Fact]
    public void RepeatedFailuresBackOffExponentially()
    {
        (PollScheduler scheduler, FakeClock clock) = Create();
        scheduler.Register("a", TimeSpan.FromSeconds(1));
        scheduler.TakeDue();
        scheduler.ReportFailure("a");
        scheduler.ReportFailure("a");

        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Empty(scheduler.TakeDue());

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(["a"], scheduler.TakeDue());
    }

    [Fact]
    public void BackoffIsCappedAtMaxBackoff()
    {
        var clock = new FakeClock(DateTimeOffset.UnixEpoch);
        var scheduler = new PollScheduler(clock, TimeSpan.FromSeconds(5));
        scheduler.Register("a", TimeSpan.FromSeconds(1));
        scheduler.TakeDue();

        for (int i = 0; i < 10; i++)
        {
            scheduler.ReportFailure("a");
        }

        clock.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal(["a"], scheduler.TakeDue());
    }

    [Fact]
    public void ReportSuccessClearsTheBackoff()
    {
        (PollScheduler scheduler, FakeClock clock) = Create();
        scheduler.Register("a", TimeSpan.FromSeconds(1));
        scheduler.TakeDue();
        scheduler.ReportFailure("a");
        scheduler.ReportFailure("a");
        scheduler.ReportSuccess("a");

        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(["a"], scheduler.TakeDue());
    }

    [Fact]
    public void BackoffOnOneKeyDoesNotDelayAnother()
    {
        (PollScheduler scheduler, FakeClock clock) = Create();
        scheduler.Register("bad", TimeSpan.FromSeconds(1));
        scheduler.Register("good", TimeSpan.FromSeconds(1));
        scheduler.TakeDue();
        scheduler.ReportFailure("bad");

        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(["good"], scheduler.TakeDue());
    }

    [Fact]
    public void TimeUntilNextDueReportsTheShortestWait()
    {
        (PollScheduler scheduler, FakeClock clock) = Create();
        scheduler.Register("fast", TimeSpan.FromSeconds(1));
        scheduler.Register("slow", TimeSpan.FromSeconds(10));
        scheduler.TakeDue();

        Assert.Equal(TimeSpan.FromSeconds(1), scheduler.TimeUntilNextDue());

        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(TimeSpan.Zero, scheduler.TimeUntilNextDue());
    }

    [Fact]
    public void TimeUntilNextDueIsInfiniteWhenNothingIsRegistered()
    {
        (PollScheduler scheduler, _) = Create();

        Assert.Equal(Timeout.InfiniteTimeSpan, scheduler.TimeUntilNextDue());
    }

    [Fact]
    public void UnregisterRemovesTheKey()
    {
        (PollScheduler scheduler, _) = Create();
        scheduler.Register("a", TimeSpan.FromSeconds(1));

        scheduler.Unregister("a");

        Assert.Empty(scheduler.Keys);
        Assert.Empty(scheduler.TakeDue());
    }

    [Fact]
    public void ManyFailuresDoNotCauseOverflowBehindTheCap()
    {
        (PollScheduler scheduler, FakeClock clock) = Create();
        scheduler.Register("a", TimeSpan.FromSeconds(1));
        scheduler.TakeDue();

        // 40 failures far exceeds the ~31 needed to overflow int on doubling
        for (int i = 0; i < 40; i++)
        {
            scheduler.ReportFailure("a");
        }

        // Key should still respect maxBackoff, not wrap around
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Empty(scheduler.TakeDue());

        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(["a"], scheduler.TakeDue());
    }

    [Fact]
    public void PathologicalIntervalRatioDoesNotOverflow()
    {
        // 1-tick interval with large maxBackoff would overflow without structural protection
        var clock = new FakeClock(DateTimeOffset.UnixEpoch);
        var scheduler = new PollScheduler(clock, TimeSpan.FromSeconds(60));
        scheduler.Register("a", TimeSpan.FromTicks(1));
        scheduler.TakeDue();

        // Enough failures to have overflowed int under old arithmetic
        for (int i = 0; i < 40; i++)
        {
            scheduler.ReportFailure("a");
        }

        // Key should still back off, not become permanently due
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Empty(scheduler.TakeDue());

        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(["a"], scheduler.TakeDue());
    }
}
