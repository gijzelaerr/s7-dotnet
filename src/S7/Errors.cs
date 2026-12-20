namespace S7;

/// <summary>Base class of every error this library raises.</summary>
public class S7Exception : Exception
{
    public S7Exception(string message) : base(message) { }
    public S7Exception(string message, Exception inner) : base(message, inner) { }
}

/// <summary>A reply or request that breaks the S7, COTP or TPKT encoding, or a PLC error answer.</summary>
public class S7ProtocolException : S7Exception
{
    public S7ProtocolException(string message, int errorCode = 0) : base(message) { ErrorCode = errorCode; }

    /// <summary>The S7 error class and code (class &lt;&lt; 8 | code), when the PLC sent one.</summary>
    public int ErrorCode { get; }
}

/// <summary>A reply whose PDU reference is older than the request's.</summary>
public sealed class S7StalePacketException : S7ProtocolException
{
    public S7StalePacketException(string message) : base(message) { }
}

/// <summary>A reply whose PDU reference is newer than the request's.</summary>
public sealed class S7PacketLostException : S7ProtocolException
{
    public S7PacketLostException(string message) : base(message) { }
}

/// <summary>The TCP or ISO connection failed or is closed.</summary>
public class S7ConnectionException : S7Exception
{
    public S7ConnectionException(string message) : base(message) { }
    public S7ConnectionException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>No reply came within the receive timeout.</summary>
public sealed class S7TimeoutException : S7ConnectionException
{
    public S7TimeoutException(string message) : base(message) { }
}

/// <summary>The PLC refused the session password or the operation needs one.</summary>
public sealed class S7AuthenticationException : S7Exception
{
    public S7AuthenticationException(string message) : base(message) { }
}
