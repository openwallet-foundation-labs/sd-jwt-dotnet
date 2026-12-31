using FluentAssertions;
using PeterO.Cbor;
using SdJwt.Net.Mdoc.Cose;
using SdJwt.Net.Mdoc.Issuer;
using SdJwt.Net.Mdoc.Models;
using SdJwt.Net.Mdoc.Verifier;
using Xunit;

namespace SdJwt.Net.Mdoc.Tests.Models;

/// <summary>
/// Tests for the <c>status</c> element of the MSO.
/// </summary>
public class MobileSecurityObjectStatusTests : TestBase
{
    // {"status_list": {"idx": 412, "uri": "https://example.com/statuslists/1"}}
    private const string StatusHex =
        "a16b7374617475735f6c697374a26369647819019c63757269782168747470733a2f2f6578616d706c652e636f6d2f7374617475736c697374732f31";

    // IssuerAuth example from draft-ietf-oauth-status-list-10 Section 6.3. RFC 10100 no longer includes it.
    private const string DraftIssuerAuth =
        "8443a10126a118215901f3308201ef30820195a00302010202140bfec7da97e048e15ac3dacb9eafe82e64fd07f5300a06082a8648ce3d04030230233114301206035504030c0b75746f7069612069616361310b3009060355040613025553301e170d3234313030313030303030305a170d3235313030313030303030305a30213112301006035504030c0975746f706961206473310b30090603550406130255533059301306072a8648ce3d020106082a8648ce3d03010703420004ace7ab7340e5d9648c5a72a9a6f56745c7aad436a03a43efea77b5fa7b88f0197d57d8983e1b37d3a539f4d588365e38cbbf5b94d68c547b5bc8731dcd2f146ba381a83081a5301c0603551d1f041530133011a00fa00d820b6578616d706c652e636f6d301e0603551d120417301581136578616d706c65406578616d706c652e636f6d301d0603551d0e0416041414e29017a6c35621ffc7a686b7b72db06cd12351301f0603551d2304183016801454fa2383a04c28e0d930792261c80c4881d2c00b300e0603551d0f0101ff04040302078030150603551d250101ff040b3009060728818c5d050102300a06082a8648ce3d0403020348003045022100b7103fd4b90529f50bd6f70c5ae5ce7f4f3d4d15a4e082812f9fa1f5c2e5aa0a0220070b2822ec7ce6c56804923a85b2cfbffd054cf9a915f070cfef7179a4bc6569590320d81859031ba766737461747573a16b7374617475735f6c697374a26369647819019c63757269782168747470733a2f2f6578616d706c652e636f6d2f7374617475736c697374732f3167646f6354797065756f72672e69736f2e31383031332e352e312e6d444c6776657273696f6e63312e306c76616c6964697479496e666fa3667369676e6564c074323032342d31302d30315431333a33303a30325a6976616c696446726f6dc074323032342d31302d30315431333a33303a30325a6a76616c6964556e74696cc074323032352d31302d30315431333a33303a30325a6c76616c756544696765737473a1716f72672e69736f2e31383031332e352e31ac005820a81d65ed5075fbd7ee19fa66e2bb3047ed826e2769873e7ef07c923da7a6f24301582048701a9546492284d266ed81d439230a582d0e1f17a08ab1859a3efe980690a4025820d11fe48c8835b30bfb3895c3905436ddfb63f59ab9eee181b1109853292a8f62035820a741bf05e20a8bc359e32426106ed0899b2c60262cc3acc637ddc9941095fb7a045820ab67cb9a8f20a8572f77f02727367d08dc8e57fb89deb46b9c626e94457b7d8b055820bacddb4142b3842bd555206eb5acb27ded063294995c7e7fefbf93ece522604d065820bfd02b3aebdc05b53b5539226c38088d6d784b0ea0fab69eb9311650a48d325307582027dab70fe71da63e5e5d199e8ae5b79cbe8904bc30c5b7544fb809e02ccb3e6a0858200dbd7ccc9c7727d3d17295f1b6f1914071670ee23d4d33530c31f1f406b8e3b7095820a5beb5efadf37f21637209abc519830681cc51f334818a823fec13b29552f5ba0a5820d8047c95f9272d7d07b2c13a9f5ac2ee02380ab272a165e569391d89a2152c3c0b582004939930ffb4911ef03487a153605a30368b69f2437d6d21b4c90f92bc144c3e6d6465766963654b6579496e666fa1696465766963654b6579a40102200121582096313d6c63e24e3372742bfdb1a33ba2c897dcd68ab8c753e4fbd48dca6b7f9a2258201fb3269edd418857de1b39a4e4a44b92fa484caa722c228288f01d0c03a2c3d66f646967657374416c676f726974686d675348412d3235365840b7c2d4abe85aa5ba814ef95de0385c71c802be8ac33a4a971a85ed800ba7acb59cb21035f4a68fc0caa450cbefd3b255aec72f83595f0ae7b7d50fe8a1c4cafe";

    private static byte[] Status => Convert.FromHexString(StatusHex);

    [Fact]
    public void VerifyIssuerAuth_WithDraftExample_ExposesStatus()
    {
        var verifier = new MdocVerifier(new MdocVerificationOptions { VerifyCertificateChain = false });

        var result = verifier.VerifyIssuerAuth(new IssuerSigned { IssuerAuth = Convert.FromHexString(DraftIssuerAuth) });

        result.Errors.Should().BeEmpty();
        result.MobileSecurityObject!.Status.Should().Equal(Status);
    }

    [Fact]
    public void ToCbor_WithStatus_WritesTopLevelStatusMap()
    {
        var mso = new MobileSecurityObject { DocType = MdlDocType, Status = Status };

        var cbor = CBORObject.DecodeFromBytes(mso.ToCbor());

        cbor["status"]["status_list"]["idx"].AsInt32().Should().Be(412);
        cbor["status"]["status_list"]["uri"].AsString().Should().Be("https://example.com/statuslists/1");
    }

    [Fact]
    public void ToCbor_WithoutStatus_OmitsStatus()
    {
        var mso = new MobileSecurityObject { DocType = MdlDocType };

        CBORObject.DecodeFromBytes(mso.ToCbor()).ContainsKey("status").Should().BeFalse();
        MobileSecurityObject.FromCbor(mso.ToCbor()).Status.Should().BeNull();
    }

    [Fact]
    public void FromCbor_WithUnknownStatusMembers_KeepsThem()
    {
        var status = CBORObject.NewMap()
            .Add("identifier_list", CBORObject.NewMap()
                .Add("id", new byte[] { 1, 2 })
                .Add("uri", "https://example.com/identifierlists/1")
                .Add("certificate", new byte[] { 3 }))
            .EncodeToBytes();
        var mso = new MobileSecurityObject { DocType = MdlDocType, Status = status };

        MobileSecurityObject.FromCbor(mso.ToCbor()).Status.Should().Equal(status);
    }

    [Fact]
    public void FromCbor_WithNullStatus_DoesNotTreatStatusAsAbsent()
    {
        var cbor = new MobileSecurityObject { DocType = MdlDocType }.ToCborObject();
        cbor["status"] = CBORObject.Null;

        MobileSecurityObject.FromCborObject(cbor).Status.Should().NotBeNull();
    }

    [Fact]
    public async Task WithStatus_WithReference_IsKeptWhenDocumentIsSerialized()
    {
        var document = await CreateBuilder().WithStatus(Status).BuildAsync(new DefaultCoseCryptoProvider());

        var parsed = Document.FromCborObject(CBORObject.DecodeFromBytes(document.ToCbor()));

        var payload = CoseSign1.FromCbor(parsed.IssuerSigned.IssuerAuth!).Payload;
        MobileSecurityObject.FromCbor(payload!).Status.Should().Equal(Status);
    }

    [Fact]
    public async Task WithStatus_WhenCallerChangesArrayLater_KeepsOriginalValue()
    {
        var status = Status;
        var builder = CreateBuilder().WithStatus(status);
        Array.Clear(status, 0, status.Length);

        var document = await builder.BuildAsync(new DefaultCoseCryptoProvider());

        var payload = CoseSign1.FromCbor(document.IssuerSigned.IssuerAuth!).Payload;
        MobileSecurityObject.FromCbor(payload!).Status.Should().Equal(Status);
    }

    [Fact]
    public void WithStatus_WithNull_ThrowsArgumentNullException()
    {
        var act = () => CreateBuilder().WithStatus(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Theory]
    [InlineData("")]         // no data
    [InlineData("a1")]       // truncated map
    [InlineData("a0")]       // empty map
    [InlineData("f6")]       // null
    [InlineData("8101")]     // array
    [InlineData("a10102")]   // integer key
    public void WithStatus_WithInvalidStatusStructure_ThrowsArgumentException(string hex)
    {
        var act = () => CreateBuilder().WithStatus(Convert.FromHexString(hex));

        act.Should().Throw<ArgumentException>();
    }

    private MdocIssuerBuilder CreateBuilder() => new MdocIssuerBuilder()
        .WithDocType(MdlDocType)
        .WithIssuerKey(IssuerSigningKey)
        .WithDeviceKey(CoseKey.FromECDsa(DeviceKey))
        .AddClaim(MdlNamespace, "family_name", "Doe");
}
