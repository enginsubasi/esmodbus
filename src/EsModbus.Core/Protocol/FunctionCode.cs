namespace EsModbus.Core.Protocol;

public enum FunctionCode : byte
{
    ReadCoils = 0x01,
    ReadDiscreteInputs = 0x02,
    ReadHoldingRegisters = 0x03,
    ReadInputRegisters = 0x04,
    WriteSingleCoil = 0x05,
    WriteSingleRegister = 0x06,
    WriteMultipleCoils = 0x0F,
    WriteMultipleRegisters = 0x10,

    /// <summary>
    /// Optional in the specification and absent from many devices, so a caller must
    /// treat an exception response to it as ordinary. Read-only: it returns the
    /// slave's identity and run status and modifies nothing, which is why the
    /// read-only Device Finder is allowed to issue it.
    /// </summary>
    ReportServerId = 0x11,
}

public enum ModbusExceptionCode : byte
{
    None = 0x00,
    IllegalFunction = 0x01,
    IllegalDataAddress = 0x02,
    IllegalDataValue = 0x03,
    SlaveDeviceFailure = 0x04,
    Acknowledge = 0x05,
    SlaveDeviceBusy = 0x06,
    MemoryParityError = 0x08,
    GatewayPathUnavailable = 0x0A,
    GatewayTargetFailedToRespond = 0x0B,
}

public static class FunctionCodeExtensions
{
    /// <summary>True when the function returns packed bits rather than 16-bit registers.</summary>
    public static bool IsBitFunction(this FunctionCode functionCode) =>
        functionCode is FunctionCode.ReadCoils or FunctionCode.ReadDiscreteInputs;
}
