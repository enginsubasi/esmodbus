using EsModbus.Core.Discovery;
using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Tests.Time;
using EsModbus.Core.Tests.Transport;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Tests.Discovery;

public class DeviceFinderTests
{
    private static readonly DateTimeOffset Start = new(2026, 8, 13, 9, 0, 0, TimeSpan.Zero);

    private static readonly LineSetting Nine600Even = new(9600, CharacterFormat.EightEvenOne);

    /// <summary>Narrow enough to run fast, wide enough that finding anything is real work.</summary>
    private static FinderOptions Narrow() => new()
    {
        PortName = "COM3",
        BaudRates = [9600, 19200],
        Formats = [CharacterFormat.EightEvenOne, CharacterFormat.EightNoneOne],
        FirstAddress = 1,
        LastAddress = 8,
        PassiveListenFirst = false,
    };

    private static DeviceFinder Finder(
        FakeModbusBus bus, IReadOnlyDictionary<string, DeviceProfile>? profiles = null) =>
        new(bus.Create,
            new SteppingClock(Start, TimeSpan.FromMilliseconds(1)),
            sleep: _ => { },
            profiles: profiles);

    [Fact]
    public void FindsADeviceThatAnswersAtOnlyOneLineSetting()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(5, Nine600Even));

        IReadOnlyList<FinderResult> results = Finder(bus).Scan(Narrow());

        FinderResult found = Assert.Single(results);
        Assert.Equal(5, found.SlaveAddress);
        Assert.Equal(Nine600Even, found.LineSetting);
        Assert.Equal(9600, found.SerialSettings.BaudRate);
        Assert.Equal("COM3", found.SerialSettings.PortName);
        Assert.True(found.Confirmed);
        Assert.Equal(DiscoveryMode.ActiveProbe, found.DiscoveryMode);
        Assert.Equal(ProbeOutcomeKind.DataReturned, found.ProbeOutcome);
        Assert.False(found.NonStandardFormat);
    }

    [Fact]
    public void AnExceptionResponseIsADetection()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(3, Nine600Even)
        {
            RejectProbeWith = ModbusExceptionCode.IllegalDataAddress,
        });

        FinderResult found = Assert.Single(Finder(bus).Scan(Narrow()));

        Assert.Equal(3, found.SlaveAddress);
        Assert.Equal(ProbeOutcomeKind.ExceptionResponse, found.ProbeOutcome);
        Assert.Equal(ModbusExceptionCode.IllegalDataAddress, found.ExceptionCode);
        Assert.True(found.Confirmed);
    }

    [Fact]
    public void EightNoneOneIsReportedAsNonStandard()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(
            new FakeModbusBus.FakeSlave(2, new LineSetting(19200, CharacterFormat.EightNoneOne)));

        Assert.True(Assert.Single(Finder(bus).Scan(Narrow())).NonStandardFormat);
    }

    [Fact]
    public void TheSweepDoesNotStopAtTheFirstDevice()
    {
        // Every responder is reported. Two devices on one bus is the normal case,
        // and two at one address is a fault the user must be shown.
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(1, Nine600Even));
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(6, Nine600Even));

        IReadOnlyList<FinderResult> results = Finder(bus).Scan(Narrow());

        Assert.Equal([(byte)1, (byte)6], results.Select(result => result.SlaveAddress));
    }

    [Fact]
    public void OneDeviceAnsweringAtTwoLineSettingsProducesTwoRows()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(4, Nine600Even));
        bus.Slaves.Add(
            new FakeModbusBus.FakeSlave(4, new LineSetting(19200, CharacterFormat.EightEvenOne)));

        Assert.Equal(2, Finder(bus).Scan(Narrow()).Count);
    }

    [Fact]
    public void StopOnFirstHitEndsTheSweepWhenAskedTo()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(1, Nine600Even));
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(6, Nine600Even));

        FinderOptions options = Narrow();
        options.StopOnFirstHit = true;

        Assert.Single(Finder(bus).Scan(options));
    }

    [Fact]
    public void PassiveTrafficDoesNotStopTheSweepBeforeAnythingAnswersAProbe()
    {
        // The passive stage fills the same candidate dictionary the sweep does, and
        // it runs first by default. Stopping on "something has been recorded" ends
        // the sweep after one probe on the normal configuration.
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(6, Nine600Even));
        bus.Unsolicited[Nine600Even] = ModbusCrc.Append([0x02, 0x03, 0x02, 0x00, 0x2A]);

        FinderOptions options = Narrow();
        options.PassiveListenFirst = true;
        options.PassiveListenMs = 50;
        options.StopOnFirstHit = true;

        IReadOnlyList<FinderResult> results = Finder(bus).Scan(options);

        Assert.Contains(results, result => result.SlaveAddress == 2);
        Assert.Contains(results, result => result.SlaveAddress == 6);
    }

    [Fact]
    public void AForeignAddressObservationDoesNotEndTheSweep()
    {
        // Another master was overheard while the address actually being probed
        // stayed silent. ProbeStrategy.IsHit deliberately excludes that kind, and
        // StopOnFirstHit must agree with it.
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(1, Nine600Even) { RespondAsAddress = 9 });
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(6, Nine600Even));

        FinderOptions options = Narrow();
        options.StopOnFirstHit = true;

        IReadOnlyList<FinderResult> results = Finder(bus).Scan(options);

        Assert.Contains(results, result => result.SlaveAddress == 9);
        Assert.Contains(results, result => result.SlaveAddress == 6);
    }

    [Fact]
    public void AnIntermittentResponderIsReportedUnconfirmedRatherThanDropped()
    {
        var bus = new FakeModbusBus();
        // Answers the sweep probe, then drops every second request, so a
        // confirmation repetition finds silence.
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(7, Nine600Even) { SilentEveryNth = 2 });

        FinderResult found = Assert.Single(Finder(bus).Scan(Narrow()));

        Assert.Equal(7, found.SlaveAddress);
        Assert.False(found.Confirmed);
    }

    [Fact]
    public void AnIdleBusFindsNothing() => Assert.Empty(Finder(new FakeModbusBus()).Scan(Narrow()));

    [Fact]
    public void NoWriteFunctionCodeIsEverIssued()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(1, Nine600Even) { ServerId = "ESMOD" });

        Finder(bus).Scan(Narrow());

        byte[] forbidden = [0x05, 0x06, 0x0F, 0x10, 0x16];
        Assert.All(bus.Written, frame => Assert.DoesNotContain(frame[1], forbidden));
    }

    [Fact]
    public void AddressZeroIsNeverAddressed()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(1, Nine600Even));

        Finder(bus).Scan(Narrow());

        Assert.All(bus.Written, frame => Assert.NotEqual(0, frame[0]));
    }

    [Fact]
    public void ReportServerIdIdentifiesAConfirmedDevice()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(1, Nine600Even) { ServerId = "ESMOD" });

        FinderResult found = Assert.Single(Finder(bus).Scan(Narrow()));

        Assert.NotNull(found.Identification);
        Assert.Equal("ESMOD", found.Identification.Detail);
    }

    [Fact]
    public void AProfileNarrowsTheSweptLineSettings()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(1, Nine600Even));

        var profiles = new Dictionary<string, DeviceProfile>(StringComparer.OrdinalIgnoreCase)
        {
            ["esmodR0001"] = new DeviceProfile
            {
                Id = "esmodR0001",
                Name = "ESMOD R0001",
                Discovery = new DiscoveryHints
                {
                    BaudRates = [9600],
                    Formats = [CharacterFormat.EightEvenOne],
                    FactoryDefaultAddress = 1,
                },
            },
        };

        FinderOptions options = Narrow();
        options.ProfileId = "ESMODR0001";   // OrdinalIgnoreCase, like every profile-id lookup

        Finder(bus, profiles).Scan(options);

        Assert.NotEmpty(bus.Opened);
        Assert.All(bus.Opened, settings => Assert.Equal(9600, settings.BaudRate));
    }

    [Fact]
    public void AProfileHintThatWouldEmptyAnAxisIsIgnored()
    {
        // Scanning nothing at all is a worse answer than ignoring a hint.
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(1, Nine600Even));

        var profiles = new Dictionary<string, DeviceProfile>(StringComparer.OrdinalIgnoreCase)
        {
            ["odd"] = new DeviceProfile
            {
                Id = "odd",
                Name = "Odd",
                Discovery = new DiscoveryHints { BaudRates = [4800] },
            },
        };

        FinderOptions options = Narrow();
        options.ProfileId = "odd";

        Assert.Single(Finder(bus, profiles).Scan(options));
    }

    [Fact]
    public void ProgressReportsWhereTheScanIs()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(1, Nine600Even));
        List<FinderProgress> reported = [];

        Finder(bus).Scan(Narrow(), new SynchronousProgress<FinderProgress>(reported.Add));

        Assert.Contains(reported, progress => progress.Stage == FinderStage.ActiveSweep);
        Assert.Contains(reported, progress => progress.Stage == FinderStage.Confirm);
        Assert.Equal(FinderStage.Done, reported[^1].Stage);
        Assert.Equal(1, reported[^1].HitCount);
    }

    [Fact]
    public void CancellationReturnsWhatWasFoundSoFarRatherThanThrowing()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(1, Nine600Even));
        using var cancellation = new CancellationTokenSource();

        IReadOnlyList<FinderResult> results = Finder(bus).Scan(
            Narrow(),
            new SynchronousProgress<FinderProgress>(_ => cancellation.Cancel()),
            cancellation.Token);

        Assert.NotNull(results);
    }

    [Fact]
    public void CancellationClosesEveryTransportItOpened()
    {
        // The bus must be left as it was found: nothing may stay open behind a
        // cancelled scan, or the channel that owns the port cannot be restarted.
        var bus = new TrackingBus();
        using var cancellation = new CancellationTokenSource();

        new DeviceFinder(
            bus.Create,
            new SteppingClock(Start, TimeSpan.FromMilliseconds(1)),
            sleep: _ => { }).Scan(
                Narrow(),
                new SynchronousProgress<FinderProgress>(_ => cancellation.Cancel()),
                cancellation.Token);

        Assert.All(bus.Created, transport => Assert.False(transport.IsOpen));
    }

    [Fact]
    public void ADeviceOutsideTheProbedRangeIsNotFound()
    {
        var bus = new FakeModbusBus();
        bus.Slaves.Add(new FakeModbusBus.FakeSlave(9, Nine600Even));

        FinderOptions options = Narrow();
        options.LastAddress = 8;

        Assert.Empty(Finder(bus).Scan(options));
    }

    [Fact]
    public void InvalidOptionsAreRejectedBeforeAnythingIsOpened()
    {
        var bus = new FakeModbusBus();
        var options = new FinderOptions { PortName = string.Empty };

        Assert.Throws<ArgumentException>(() => Finder(bus).Scan(options));
        Assert.Empty(bus.Opened);
    }

    /// <summary>
    /// <see cref="Progress{T}"/> posts to a synchronization context, so a test using
    /// it would assert against an empty list. This calls back inline.
    /// </summary>
    private sealed class SynchronousProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    /// <summary>Records every transport handed out, so disposal can be asserted.</summary>
    private sealed class TrackingBus
    {
        public List<FakeSerialTransport> Created { get; } = [];

        public ISerialTransport Create(SerialSettings settings)
        {
            var transport = new FakeSerialTransport();
            Created.Add(transport);
            return transport;
        }
    }
}
