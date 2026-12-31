using FluentAssertions;
using SdJwt.Net.Wallet.Core;
using SdJwt.Net.Wallet.Formats;
using SdJwt.Net.Wallet.Storage;
using Xunit;

namespace SdJwt.Net.Wallet.Tests.Formats;

/// <summary>
/// Tests for the SD-JWT VC format identifier and its legacy alias.
/// </summary>
public class SdJwtVcFormatIdTests
{
    [Fact]
    public void Plugin_ReportsCurrentFormatIdentifiers()
    {
        new SdJwtVcFormatPlugin().FormatId.Should().Be("dc+sd-jwt");
        SdJwtVcFormatPlugin.MimeType.Should().Be("application/dc+sd-jwt");
    }

    [Theory]
    [InlineData("vc+sd-jwt", "dc+sd-jwt")]
    [InlineData("dc+sd-jwt", "vc+sd-jwt")]
    public async Task QueryAsync_WithEitherSdJwtVcFormatId_FindsCredential(string storedFormat, string queriedFormat)
    {
        var store = new InMemoryCredentialStore();
        await store.StoreAsync(new StoredCredential { Format = storedFormat, Type = "pid" });
        await store.StoreAsync(new StoredCredential { Format = "mso_mdoc", Type = "pid" });

        var results = await store.QueryAsync(new CredentialQuery { FormatId = queriedFormat });

        results.Should().ContainSingle().Which.Format.Should().Be(storedFormat);
    }

    [Theory]
    [InlineData("vc+sd-jwt")]
    [InlineData("dc+sd-jwt")]
    public async Task FindMatchingAsync_WithEitherSdJwtVcFormatId_FindsCredential(string requiredFormat)
    {
        var store = new InMemoryCredentialStore();
        await store.StoreAsync(new StoredCredential { Format = "vc+sd-jwt", Type = "pid" });

        var results = await store.FindMatchingAsync("pid", requiredFormat: requiredFormat);

        results.Should().ContainSingle();
    }
}
