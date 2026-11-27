using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;
using PopulationDataFacade.Api.Security;
using Xunit;

namespace PopulationDataFacade.IntegrationTests;

public sealed class StsLocalTrustTests
{
    [Fact]
    public void Public_RSA_keys_are_accepted_with_multiple_explicit_key_identifiers()
    {
        var options = Options(Key(), Key());
        Assert.Equal(2, options.ValidateAndReadSigningKeys().Count);
        Assert.Equal(["segselv"], options.RepresentationTypes);
    }

    [Theory]
    [InlineData("private-key")]
    [InlineData("weak-key")]
    [InlineData("symmetric-key")]
    [InlineData("missing-kid")]
    [InlineData("duplicate-kid")]
    [InlineData("wrong-algorithm")]
    [InlineData("encryption-key")]
    [InlineData("sign-operation")]
    [InlineData("invalid-modulus")]
    [InlineData("empty-keys")]
    [InlineData("invalid-json")]
    public void Unsafe_trust_material_is_rejected_without_echoing_it(string scenario)
    {
        var key = Key(includePrivate: scenario == "private-key", size: scenario == "weak-key" ? 1024 : 2048);
        switch (scenario)
        {
            case "symmetric-key": key = new JsonWebKey { Kty = "oct", K = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32)), Kid = "symmetric" }; break;
            case "missing-kid": key.Kid = null; break;
            case "wrong-algorithm": key.Alg = "RS512"; break;
            case "encryption-key": key.Use = "enc"; break;
            case "sign-operation": key.KeyOps.Add("sign"); break;
            case "invalid-modulus": key.N = "invalid!"; break;
        }
        var options = scenario switch
        {
            "empty-keys" => Options(),
            "duplicate-kid" => Options(key, key),
            _ => Options(key)
        };
        if (scenario == "invalid-json") options.PublicJwks = "not-json";

        var exception = Assert.Throws<InvalidOperationException>(() => options.ValidateAndReadSigningKeys());
        Assert.Contains("StsLocal:PublicJwks", exception.Message);
        Assert.Null(exception.InnerException);
        Assert.False(exception.Message.Contains(options.PublicJwks, StringComparison.Ordinal));
    }

    [Fact]
    public void Explicit_representation_configuration_replaces_the_default()
    {
        var options = Options(Key());
        options.AllowedRepresentationTypes = ["fullmakt"];
        options.ValidateAndReadSigningKeys();
        Assert.DoesNotContain("segselv", options.RepresentationTypes);
        options.AllowedRepresentationTypes = [];
        Assert.Throws<InvalidOperationException>(() => options.ValidateAndReadSigningKeys());
    }

    private static StsLocalOptions Options(params JsonWebKey[] keys) => new()
    {
        Issuer = "urn:local:sts-tests",
        Audience = "urn:local:fhir-tests",
        PublicJwks = JsonSerializer.Serialize(new { keys })
    };

    private static JsonWebKey Key(bool includePrivate = false, int size = 2048)
    {
        using var rsa = RSA.Create(size);
        return JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(rsa.ExportParameters(includePrivate))
        {
            KeyId = Guid.NewGuid().ToString("N")
        });
    }
}
