using EsModbus.Core.Profiles;
using EsModbus.Core.Protocol;
using EsModbus.Core.Time;
using EsModbus.Core.Transport;

namespace EsModbus.Core.Discovery;

/// <summary>
/// Sweeps a serial port for Modbus RTU slaves whose baud rate, character format and
/// address are unknown, in three stages: listen, sweep, confirm and identify.
///
/// Read-only by construction. The only function codes it can issue are 0x03 (the
/// probe), 0x11 (identification) and whatever read codes a profile's identification
/// registers name. No write function code and no broadcast appears anywhere in this
/// file, and a test asserts it over every frame the finder puts on the bus.
///
/// Runs on the caller's thread, takes a <see cref="CancellationToken"/> and reports
/// through <see cref="IProgress{T}"/>: a scan that may run for minutes must be
/// cancellable at any point and must show where it is.
/// </summary>
public sealed class DeviceFinder(
    Func<SerialSettings, ISerialTransport> transportFactory,
    IClock clock,
    Action<TimeSpan>? sleep = null,
    IReadOnlyDictionary<string, DeviceProfile>? profiles = null)
{
    private readonly Action<TimeSpan> sleep = sleep ?? Thread.Sleep;

    private sealed record Candidate(
        byte Address,
        LineSetting LineSetting,
        SerialSettings Settings,
        ProbeOutcomeKind Outcome,
        ModbusExceptionCode ExceptionCode,
        DiscoveryMode Mode,
        DateTimeOffset FirstSeen,
        TimeSpan ResponseTime);

    public IReadOnlyList<FinderResult> Scan(
        FinderOptions options,
        IProgress<FinderProgress>? progress = null,
        CancellationToken token = default)
    {
        IReadOnlyList<string> problems = options.Validate();

        if (problems.Count > 0)
        {
            // Thrown, not returned: the view model validates before it ever gets
            // here, so reaching this is a programming error rather than a
            // misconfiguration a technician can fix in the form.
            throw new ArgumentException(string.Join(" ", problems), nameof(options));
        }

        DiscoveryHints? hints = ResolveHints(options.ProfileId);
        var template = new SerialSettings { PortName = options.PortName };

        (List<int> baudRates, List<CharacterFormat> formats) = Narrow(options, hints);

        List<LineSetting> lineSettings = [.. FinderOrdering.LineSettings(baudRates, formats)];
        IReadOnlyList<byte> addresses =
            FinderOrdering.Addresses(options, hints?.FactoryDefaultAddress);

        Dictionary<(byte, LineSetting), Candidate> candidates = [];
        int total = (options.PassiveListenFirst ? lineSettings.Count : 0)
            + (lineSettings.Count * addresses.Count);
        int completed = 0;

        void Report(FinderStage stage, LineSetting line, byte address) =>
            progress?.Report(new FinderProgress(
                stage, line, address, completed, total, candidates.Count));

        if (options.PassiveListenFirst)
        {
            ListenPassively(
                options, template, lineSettings, candidates, Report, ref completed, token);

            // Traffic was heard somewhere, so sweep those settings first. The active
            // sweep still runs in full, because every responder must be reported;
            // this only brings the likely answer out of it sooner.
            List<LineSetting> heard =
                [.. candidates.Values.Select(candidate => candidate.LineSetting).Distinct()];

            if (heard.Count > 0)
            {
                lineSettings = [.. heard, .. lineSettings.Except(heard)];
            }
        }

        SweepActively(
            options, template, lineSettings, addresses, candidates, Report, ref completed, token);

        List<FinderResult> results = ConfirmAndIdentify(
            options, candidates.Values, hints, Report, token);

        completed = total;
        Report(FinderStage.Done, default, 0);

        return results;
    }

    /// <summary>
    /// A product profile narrows the axes; a generic scan sweeps everything. The
    /// narrowing is an intersection, never a replacement: a user who deselected 8N2
    /// does not get it back by picking a profile that supports it.
    ///
    /// Returns the two axes rather than a whole <see cref="FinderOptions"/>. A fresh
    /// options object would carry the defaults of every field this method does not
    /// copy — the timeouts, the listen window, the repetition count — and the first
    /// caller to read one of those from the narrowed object would silently get a
    /// default instead of the user's value.
    /// </summary>
    private static (List<int> BaudRates, List<CharacterFormat> Formats) Narrow(
        FinderOptions options, DiscoveryHints? hints)
    {
        if (hints is null)
        {
            return (options.BaudRates, options.Formats);
        }

        List<int> baudRates = hints.BaudRates.Count == 0
            ? options.BaudRates
            : [.. options.BaudRates.Where(hints.BaudRates.Contains)];

        List<CharacterFormat> formats = hints.Formats.Count == 0
            ? options.Formats
            : [.. options.Formats.Where(hints.Formats.Contains)];

        // An intersection that empties an axis would scan nothing at all, which is a
        // worse answer than ignoring the hint.
        return (
            baudRates.Count > 0 ? baudRates : options.BaudRates,
            formats.Count > 0 ? formats : options.Formats);
    }

    private DiscoveryHints? ResolveHints(string? profileId) =>
        profileId is not null
        && profiles is not null
        && profiles.TryGetValue(profileId, out DeviceProfile? profile)
            ? profile.Discovery
            : null;

    private void ListenPassively(
        FinderOptions options,
        SerialSettings template,
        IReadOnlyList<LineSetting> lineSettings,
        Dictionary<(byte, LineSetting), Candidate> candidates,
        Action<FinderStage, LineSetting, byte> report,
        ref int completed,
        CancellationToken token)
    {
        TimeSpan window = TimeSpan.FromMilliseconds(options.PassiveListenMs);

        foreach (LineSetting line in lineSettings)
        {
            if (token.IsCancellationRequested)
            {
                return;
            }

            SerialSettings settings = SerialFormats.With(template, line.BaudRate, line.Format);

            using ISerialTransport transport = transportFactory(settings);
            transport.Open();

            foreach (ObservedFrame frame in PassiveListener.Listen(
                transport, window, settings.InterFrameDelay(), clock, token))
            {
                if (frame.Address is < FinderOptions.MinAddress or > FinderOptions.MaxAddress)
                {
                    continue;
                }

                Record(
                    candidates,
                    new Candidate(
                        frame.Address,
                        line,
                        settings,
                        ProbeOutcomeKind.DataReturned,
                        ModbusExceptionCode.None,
                        DiscoveryMode.PassiveObservation,
                        frame.SeenUtc,
                        TimeSpan.Zero));
            }

            completed++;
            report(FinderStage.PassiveListen, line, 0);
        }
    }

    private void SweepActively(
        FinderOptions options,
        SerialSettings template,
        IReadOnlyList<LineSetting> lineSettings,
        IReadOnlyList<byte> addresses,
        Dictionary<(byte, LineSetting), Candidate> candidates,
        Action<FinderStage, LineSetting, byte> report,
        ref int completed,
        CancellationToken token)
    {
        foreach (LineSetting line in lineSettings)
        {
            if (token.IsCancellationRequested)
            {
                return;
            }

            SerialSettings settings = SerialFormats.With(template, line.BaudRate, line.Format);
            TimeSpan timeout = ProbeStrategy.TimeoutFor(
                line.BaudRate, options.MinProbeTimeoutMs, options.ProbeTimeoutMarginMs);
            TimeSpan gap = settings.InterFrameDelay();

            // Reconfiguring the port and resynchronising is what costs; changing the
            // address costs one frame. That is why the address loop is the inner one.
            using ISerialTransport transport = transportFactory(settings);
            transport.Open();

            foreach (byte address in addresses)
            {
                if (token.IsCancellationRequested)
                {
                    return;
                }

                sleep(gap);
                ProbeResult result = ProbeStrategy.Probe(transport, address, timeout, clock);
                completed++;

                if (result.IsHit)
                {
                    Record(
                        candidates,
                        new Candidate(
                            address,
                            line,
                            settings,
                            result.Kind == ProbeResultKind.ExceptionResponse
                                ? ProbeOutcomeKind.ExceptionResponse
                                : ProbeOutcomeKind.DataReturned,
                            result.ExceptionCode,
                            DiscoveryMode.ActiveProbe,
                            clock.UtcNow,
                            result.Elapsed));
                }
                else if (result.Kind == ProbeResultKind.ForeignAddress
                    && result.RespondingAddress >= FinderOptions.MinAddress
                    && result.RespondingAddress <= FinderOptions.MaxAddress)
                {
                    // Free information: another master is talking, or another device
                    // is answering. Recorded without being probed.
                    Record(
                        candidates,
                        new Candidate(
                            result.RespondingAddress,
                            line,
                            settings,
                            ProbeOutcomeKind.DataReturned,
                            ModbusExceptionCode.None,
                            DiscoveryMode.PassiveObservation,
                            clock.UtcNow,
                            result.Elapsed));
                }

                report(FinderStage.ActiveSweep, line, address);

                // Only the address currently being probed ends the sweep. The
                // dictionary also holds passive observations and foreign-address
                // observations, neither of which is the device the user asked to
                // find; counting them stops the sweep on the first probe of the
                // default configuration, hit or miss.
                if (options.StopOnFirstHit && result.IsHit)
                {
                    return;
                }
            }
        }
    }

    private List<FinderResult> ConfirmAndIdentify(
        FinderOptions options,
        IEnumerable<Candidate> candidates,
        DiscoveryHints? hints,
        Action<FinderStage, LineSetting, byte> report,
        CancellationToken token)
    {
        List<FinderResult> results = [];
        TimeSpan timeout = TimeSpan.FromMilliseconds(options.ConfirmTimeoutMs);

        foreach (IGrouping<LineSetting, Candidate> group in
            candidates.GroupBy(candidate => candidate.LineSetting))
        {
            SerialSettings settings = group.First().Settings;
            TimeSpan gap = settings.InterFrameDelay();

            using ISerialTransport transport = transportFactory(settings);

            if (!token.IsCancellationRequested)
            {
                transport.Open();
            }

            foreach (Candidate candidate in group.OrderBy(entry => entry.Address))
            {
                bool confirmed = false;
                DeviceIdentification? identification = null;

                if (!token.IsCancellationRequested)
                {
                    report(FinderStage.Confirm, candidate.LineSetting, candidate.Address);
                    confirmed = Confirm(transport, candidate.Address, options, timeout, gap);

                    if (confirmed)
                    {
                        report(FinderStage.Identify, candidate.LineSetting, candidate.Address);
                        sleep(gap);

                        // Identification failure never downgrades a hit.
                        identification = DeviceIdentifier.Identify(
                            new ModbusRtuClient(transport, timeout),
                            candidate.Address,
                            options.ProfileId ?? string.Empty,
                            hints);
                    }
                }

                results.Add(new FinderResult
                {
                    SlaveAddress = candidate.Address,
                    SerialSettings = settings,
                    LineSetting = candidate.LineSetting,
                    NonStandardFormat = !SerialFormats.IsStandard(candidate.LineSetting.Format),
                    Confirmed = confirmed,
                    DiscoveryMode = candidate.Mode,
                    ProbeOutcome = candidate.Outcome,
                    ExceptionCode = candidate.ExceptionCode,
                    Identification = identification,
                    FirstSeen = candidate.FirstSeen,
                    ResponseTime = candidate.ResponseTime,
                });
            }
        }

        return results;
    }

    /// <summary>
    /// Re-probes with a longer timeout and at least two repetitions. Every
    /// repetition must answer: a candidate that does not answer consistently is
    /// reported unconfirmed rather than dropped, because an intermittent responder
    /// is itself a finding worth showing.
    /// </summary>
    private bool Confirm(
        ISerialTransport transport,
        byte address,
        FinderOptions options,
        TimeSpan timeout,
        TimeSpan gap)
    {
        for (int attempt = 0; attempt < options.ConfirmRepetitions; attempt++)
        {
            sleep(gap);

            if (!ProbeStrategy.Probe(transport, address, timeout, clock).IsHit)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// One row per address per line setting. An active probe supersedes a passive
    /// observation of the same address: it proves more, and it carries a response
    /// time worth showing.
    /// </summary>
    private static void Record(
        Dictionary<(byte, LineSetting), Candidate> candidates, Candidate candidate)
    {
        (byte, LineSetting) key = (candidate.Address, candidate.LineSetting);

        if (!candidates.TryGetValue(key, out Candidate? existing)
            || (existing.Mode == DiscoveryMode.PassiveObservation
                && candidate.Mode == DiscoveryMode.ActiveProbe))
        {
            candidates[key] = candidate;
        }
    }
}
