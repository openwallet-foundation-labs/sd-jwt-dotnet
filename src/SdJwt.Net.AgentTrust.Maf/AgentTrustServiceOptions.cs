using SdJwt.Net.AgentTrust.Core;
using SdJwt.Net.AgentTrust.Policy;

namespace SdJwt.Net.AgentTrust.Maf;

/// <summary>
/// Service registration options for MAF integration.
/// </summary>
public record AgentTrustServiceOptions
{
    /// <summary>
    /// Nonce store type. When null, a registered store is kept, or <see cref="MemoryNonceStore"/> is used.
    /// </summary>
    public Type? NonceStoreType
    {
        get; set;
    }

    /// <summary>
    /// Receipt writer type. When null, a registered writer is kept, or <see cref="LoggingReceiptWriter"/> is used.
    /// </summary>
    public Type? ReceiptWriterType
    {
        get; set;
    }

    /// <summary>
    /// Policy engine type. When null, a registered engine is kept, or every call is denied.
    /// </summary>
    public Type? PolicyEngineType
    {
        get; set;
    }
}
