using EsModbus.Core.Transport;

namespace EsModbus.Core.Discovery;

/// <summary>
/// The search space and the timings, persisted as JSON alongside the rest of the
/// application's settings. Every axis is user-configurable, and narrowing any of
/// them is the main lever on scan duration.
/// </summary>
public sealed class FinderOptions
{
    /// <summary>§2.2 reserves address 0 for broadcast, which is never probed.</summary>
    public const byte MinAddress = 1;

    /// <summary>§2.2 reserves 248–255, which are never probed.</summary>
    public const byte MaxAddress = 247;

    public int SchemaVersion { get; set; } = 1;

    public string PortName { get; set; } = "COM1";

    public List<int> BaudRates { get; set; } = [.. SerialFormats.StandardBaudRates];

    public List<CharacterFormat> Formats { get; set; } = [.. SerialFormats.All];

    public byte FirstAddress { get; set; } = MinAddress;

    public byte LastAddress { get; set; } = MaxAddress;

    /// <summary>Stage 1. Runs first and by default: nothing is sent and nothing is at risk.</summary>
    public bool PassiveListenFirst { get; set; } = true;

    public int PassiveListenMs { get; set; } = 500;

    /// <summary>Floor under the per-probe timeout, which is the dominant cost of the scan.</summary>
    public int MinProbeTimeoutMs { get; set; } = 50;

    public int ProbeTimeoutMarginMs { get; set; } = 25;

    /// <summary>
    /// Stage 3 repetitions. A candidate that does not answer consistently is
    /// reported unconfirmed rather than dropped, because an intermittent responder
    /// is itself a finding worth showing.
    /// </summary>
    public int ConfirmRepetitions { get; set; } = 2;

    public int ConfirmTimeoutMs { get; set; } = 1000;

    /// <summary>
    /// Off by default. A bus with two devices at the same address is a fault the
    /// user needs to see, and stopping at the first one hides it.
    /// </summary>
    public bool StopOnFirstHit { get; set; }

    /// <summary>
    /// Optional product profile. When it carries discovery hints, they narrow the
    /// axes and reorder them; the generic sweep is what runs without one.
    /// </summary>
    public string? ProfileId { get; set; }

    /// <summary>
    /// Every problem at once, not the first: this drives a form, and reporting one
    /// error per attempt makes a misconfigured scan a guessing game. Empty means
    /// fit to run.
    /// </summary>
    public IReadOnlyList<string> Validate()
    {
        List<string> problems = [];

        if (string.IsNullOrWhiteSpace(PortName))
        {
            problems.Add("A serial port must be selected.");
        }

        if (BaudRates.Count == 0)
        {
            problems.Add("At least one baud rate must be selected.");
        }

        if (BaudRates.Any(rate => rate <= 0))
        {
            problems.Add("Baud rates must be positive.");
        }

        if (Formats.Count == 0)
        {
            problems.Add("At least one character format must be selected.");
        }

        if (FirstAddress < MinAddress)
        {
            problems.Add(
                $"The first address must be at least {MinAddress}; 0 is the broadcast address.");
        }

        if (LastAddress > MaxAddress)
        {
            problems.Add(
                $"The last address must be at most {MaxAddress}; 248 and above are reserved.");
        }

        if (FirstAddress > LastAddress)
        {
            problems.Add("The address range is inverted: the first address is above the last.");
        }

        if (PassiveListenMs <= 0)
        {
            problems.Add("The passive listen window must be positive.");
        }

        if (MinProbeTimeoutMs <= 0)
        {
            problems.Add("The minimum probe timeout must be positive.");
        }

        if (ProbeTimeoutMarginMs < 0)
        {
            problems.Add("The probe timeout margin cannot be negative.");
        }

        if (ConfirmRepetitions < 1)
        {
            problems.Add("At least one confirmation repetition is required.");
        }

        if (ConfirmTimeoutMs <= 0)
        {
            problems.Add("The confirmation timeout must be positive.");
        }

        return problems;
    }
}
