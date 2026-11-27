using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using PopulationDataFacade.Core;
using PopulationDataFacade.Infrastructure.Configuration;
using PopulationDataFacade.Infrastructure.Dhg;
using Xunit;

namespace PopulationDataFacade.Tests;

public sealed class StsDhgAuthorizationProviderTests
{
    private const string Audience = "urn:test:shared-citizen-resource";
    private static readonly Uri Root = new("https://maternity-record.hit.test.nhn.no/api/maternity-record/v1/");

    [Theory]
    [InlineData("https://other.test.nhn.no/api/maternity-record/v1/status", "GET")]
    [InlineData("https://maternity-record.hit.test.nhn.no/api/maternity-record/v1/status?patient=anything", "GET")]
    [InlineData("https://maternity-record.hit.test.nhn.no/api/maternity-record/v1/status", "POST")]
    [InlineData("https://maternity-record.hit.test.nhn.no/api/maternity-record/v1/status/", "POST")]
    [InlineData("https://maternity-record.hit.test.nhn.no/api/maternity-record/v1/status/?patient=anything", "GET")]
    [InlineData("https://maternity-record.hit.test.nhn.no/api/maternity-record/v1/status/extra", "GET")]
    [InlineData("https://maternity-record.hit.test.nhn.no/api/maternity-record/v1/history", "GET")]
    [InlineData("https://maternity-record.hit.test.nhn.no/api/maternity-record/v1/record/not-a-guid", "GET")]
    [InlineData("https://maternity-record.hit.test.nhn.no/api/maternity-record/v1/record/0f0b2f66-34f2-490b-a089-aaa6aa4c9825/clinicalTests", "GET")]
    public async Task Forwarding_is_confined_to_reading_status_and_one_record(string destination, string method)
    {
        var error = await Assert.ThrowsAsync<PopulationDataException>(() => Provider().AuthorizeAsync(
            Token(), new HttpMethod(method), new Uri(destination), null, TestContext.Current.CancellationToken));
        Assert.Equal(PopulationErrorKind.Forbidden, error.Kind);
    }

    [Theory]
    [InlineData("other", false)]
    [InlineData(Audience, true)]
    public async Task Audience_and_expiry_are_rechecked_for_every_outgoing_call(string audience, bool expired)
    {
        var error = await Assert.ThrowsAsync<PopulationDataException>(() => Provider().AuthorizeAsync(
            Token(audience, expired), HttpMethod.Get, new Uri(Root, "status/"), null, TestContext.Current.CancellationToken));
        Assert.Equal(PopulationErrorKind.Unauthorized, error.Kind);
    }

    [Fact]
    public async Task Disabled_forwarding_is_rejected()
    {
        var provider = Provider(forwarding: false);
        var error = await Assert.ThrowsAsync<PopulationDataException>(() => provider.AuthorizeAsync(
            Token(), HttpMethod.Get, new Uri(Root, "status/"), null, TestContext.Current.CancellationToken));
        Assert.Equal(PopulationErrorKind.SourceUnavailable, error.Kind);
    }

    [Fact]
    public async Task Malformed_token_errors_do_not_echo_token_material()
    {
        const string malformed = "sensitive-malformed-token";
        var error = await Assert.ThrowsAsync<PopulationDataException>(() => Provider().AuthorizeAsync(
            malformed, HttpMethod.Get, new Uri(Root, "status/"), null, TestContext.Current.CancellationToken));
        Assert.Equal(PopulationErrorKind.Unauthorized, error.Kind);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain(malformed, error.Message);
    }

    [Fact]
    public async Task Tokens_are_not_cached_between_requests_and_sensitive_records_are_redacted()
    {
        var provider = Provider();
        var firstToken = Token();
        var secondToken = Token();
        var first = await provider.AuthorizeAsync(firstToken, HttpMethod.Get, new Uri(Root, "status/"), null, TestContext.Current.CancellationToken);
        var second = await provider.AuthorizeAsync(secondToken, HttpMethod.Get, new Uri(Root, "status/"), null, TestContext.Current.CancellationToken);
        Assert.True(first.AccessToken == firstToken && second.AccessToken == secondToken && firstToken != secondToken);
        Assert.Equal(DhgAuthorizationScheme.Bearer, second.Scheme);
        Assert.Equal("DhgAuthorization { [redacted] }", second.ToString());
        var context = new PatientRequestContext("id", "01019012345", secondToken, "correlation");
        Assert.Equal("PatientRequestContext { [redacted] }", context.ToString());
    }

    private static StsDhgAuthorizationProvider Provider(bool forwarding = true) => new(
        Options.Create(new StsDhgOptions { ForwardIncomingToken = forwarding, Audience = Audience }),
        Options.Create(new DhgOptions { BaseUrl = Root, StatusPath = "status/" }));

    private static string Token(string audience = Audience, bool expired = false)
    {
        using var rsa = RSA.Create(2048);
        var now = DateTimeOffset.UtcNow;
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(JsonSerializer.Serialize(new
        {
            aud = audience, sub = "01019012345", nbf = now.AddMinutes(-2).ToUnixTimeSeconds(),
            exp = (expired ? now.AddSeconds(-1) : now.AddMinutes(1)).ToUnixTimeSeconds()
        }), new SigningCredentials(new RsaSecurityKey(rsa), SecurityAlgorithms.RsaSha256));
    }
}
