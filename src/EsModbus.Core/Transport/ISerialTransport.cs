namespace EsModbus.Core.Transport;

/// <summary>
/// The hardware seam. Everything above this interface is testable without a serial port.
/// Implementations throw <see cref="IOException"/> when the underlying port disappears.
/// </summary>
public interface ISerialTransport : IDisposable
{
    bool IsOpen { get; }

    void Open();

    void Close();

    /// <summary>Drops anything left in the driver buffers before starting a transaction.</summary>
    void DiscardBuffers();

    void Write(byte[] data);

    /// <summary>
    /// Reads up to <paramref name="count"/> bytes. Returns the number actually read,
    /// which is fewer than requested when <paramref name="timeout"/> elapses first.
    /// </summary>
    int Read(byte[] buffer, int offset, int count, TimeSpan timeout);
}
