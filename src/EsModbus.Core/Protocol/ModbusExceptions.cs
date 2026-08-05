namespace EsModbus.Core.Protocol;

public abstract class ModbusProtocolException(string message) : Exception(message);

/// <summary>No response, or an incomplete response, arrived within the timeout.</summary>
public sealed class ModbusTimeoutException(string message) : ModbusProtocolException(message);

/// <summary>A frame arrived but its CRC did not match. Usually cabling or termination.</summary>
public sealed class ModbusCrcException(string message) : ModbusProtocolException(message);

/// <summary>A frame arrived but its structure was wrong: bad slave id, function or length.</summary>
public sealed class ModbusFramingException(string message) : ModbusProtocolException(message);

/// <summary>The slave answered with an exception response. The request itself was rejected.</summary>
public sealed class ModbusExceptionResponseException(ModbusExceptionCode code)
    : ModbusProtocolException($"Modbus exception response: {code}.")
{
    public ModbusExceptionCode Code { get; } = code;
}
