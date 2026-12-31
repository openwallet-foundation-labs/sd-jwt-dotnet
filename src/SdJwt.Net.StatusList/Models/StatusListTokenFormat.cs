namespace SdJwt.Net.StatusList.Models;

/// <summary>
/// Formats of a Status List Token defined in RFC 10100 Section 5.
/// </summary>
public enum StatusListTokenFormat
{
    /// <summary>
    /// JSON Web Token (<c>application/statuslist+jwt</c>).
    /// </summary>
    Jwt = 0,

    /// <summary>
    /// CBOR Web Token (<c>application/statuslist+cwt</c>).
    /// </summary>
    Cwt = 1
}
