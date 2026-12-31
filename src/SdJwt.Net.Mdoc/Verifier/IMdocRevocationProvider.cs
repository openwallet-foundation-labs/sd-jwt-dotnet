namespace SdJwt.Net.Mdoc.Verifier;

/// <summary>
/// Provides MSO revocation checking for mdoc documents per ISO 18013-5.
/// </summary>
/// <remarks>
/// Implement one of the two methods. Implement the one that receives a <see cref="MdocRevocationContext"/>
/// to check an individual credential through the status reference in its MSO.
/// Throw an exception when the check cannot be completed. The verifier then rejects the mdoc.
/// </remarks>
public interface IMdocRevocationProvider
{
    /// <summary>
    /// Checks whether the Mobile Security Object has been revoked, using only its issuer and document type.
    /// </summary>
    /// <param name="issuerCertificate">The issuer certificate bytes from x5chain.</param>
    /// <param name="docType">The document type.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> if the credential is revoked; otherwise <c>false</c>.</returns>
    Task<bool> IsRevokedAsync(byte[] issuerCertificate, string docType, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The revocation provider does not implement a revocation check.");

    /// <summary>
    /// Checks whether the Mobile Security Object has been revoked. The verifier calls this method.
    /// By default it calls the method that takes the issuer certificate and document type.
    /// </summary>
    /// <param name="context">The mdoc to check, including its status reference.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>false</c> only if the credential is known to be valid; <c>true</c> if it is revoked or suspended.</returns>
    Task<bool> IsRevokedAsync(MdocRevocationContext context, CancellationToken cancellationToken = default) =>
        IsRevokedAsync(context.IssuerCertificate, context.DocType, cancellationToken);
}
