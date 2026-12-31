namespace SdJwt.Net.StatusList.Models;

/// <summary>
/// Constants for Token Status List processing.
/// </summary>
public static class StatusListConstants
{
    /// <summary>
    /// The implemented Token Status List specification.
    /// </summary>
    public const string SpecificationVersion = "RFC 10100";

    /// <summary>
    /// JWT media type for a Status List Token.
    /// </summary>
    public const string JwtMediaType = "application/statuslist+jwt";

    /// <summary>
    /// CWT media type for a Status List Token.
    /// </summary>
    public const string CwtMediaType = "application/statuslist+cwt";

    /// <summary>
    /// CoAP Content-Format ID registered for <see cref="CwtMediaType"/>.
    /// </summary>
    public const int CwtContentFormatId = 279;

    /// <summary>
    /// JWT type header for a Status List Token.
    /// </summary>
    public const string JwtType = "statuslist+jwt";
}
