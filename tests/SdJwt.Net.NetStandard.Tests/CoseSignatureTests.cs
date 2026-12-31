using System.Security.Cryptography;
using FluentAssertions;
using SdJwt.Net.Mdoc.Cose;
using Xunit;

namespace SdJwt.Net.NetStandard.Tests;

/// <summary>
/// Tests COSE signatures of the netstandard2.1 build.
/// </summary>
public class CoseSignatureTests
{
    private readonly DefaultCoseCryptoProvider _provider = new();

    [Theory]
    [InlineData("nistP256", CoseAlgorithm.ES256, 64)]
    [InlineData("nistP384", CoseAlgorithm.ES384, 96)]
    [InlineData("nistP521", CoseAlgorithm.ES512, 132)]
    public void Verify_WithOwnSignature_ReturnsTrue(string curve, CoseAlgorithm algorithm, int signatureLength)
    {
        using var key = ECDsa.Create(ECCurve.CreateFromFriendlyName(curve));

        var signed = Sign(key, algorithm);

        signed.Signature.Should().HaveCount(signatureLength);
        _provider.Verify(signed, key).Should().BeTrue();
    }

    [Fact]
    public void Verify_WithChangedPayload_ReturnsFalse()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var signed = Sign(key, CoseAlgorithm.ES256);
        signed.Payload = [9, 9, 9];

        _provider.Verify(signed, key).Should().BeFalse();
    }

    [Fact]
    public void Verify_WithAnotherKey_ReturnsFalse()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        _provider.Verify(Sign(key, CoseAlgorithm.ES256), otherKey).Should().BeFalse();
    }

    private CoseSign1 Sign(ECDsa key, CoseAlgorithm algorithm) =>
        CoseSign1.FromCbor(_provider.Sign(new CoseSign1 { Algorithm = algorithm, Payload = [1, 2, 3] }, key));
}
