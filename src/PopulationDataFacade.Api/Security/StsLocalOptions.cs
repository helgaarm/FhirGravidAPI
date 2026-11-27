using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;

namespace PopulationDataFacade.Api.Security;

// Explicit local trust configuration, not a claim about the internal STS contract.
// Keys are pinned until restart. Discovery and automatic key rotation belong to step 2.
public class StsLocalOptions
{
    public const string SectionName = "StsLocal";
    public string Issuer { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;
    public string PublicJwks { get; set; } = string.Empty;
    public string RequiredScope { get; set; } = "digitalthelsekortgravide";
    public string[]? AllowedRepresentationTypes { get; set; }
    public IReadOnlyCollection<string> RepresentationTypes => AllowedRepresentationTypes ?? ["segselv"];

    public IReadOnlyCollection<SecurityKey> ValidateAndReadSigningKeys()
    {
        ValidateClaimsConfiguration();
        return ReadPublicSigningKeys(PublicJwks);
    }

    public void ValidateClaimsConfiguration()
    {
        if (string.IsNullOrWhiteSpace(Issuer) || string.IsNullOrWhiteSpace(Audience))
            throw new InvalidOperationException("StsLocal:Issuer and StsLocal:Audience must be explicitly configured.");
        if (string.IsNullOrWhiteSpace(RequiredScope) || RequiredScope.Any(character => char.IsWhiteSpace(character) || character == ','))
            throw new InvalidOperationException("StsLocal:RequiredScope must contain exactly one scope.");
        if (RepresentationTypes.Count == 0 || RepresentationTypes.Any(value =>
                value is not ("segselv" or "fullmakt" or "foreldrerepresentasjon")))
            throw new InvalidOperationException("StsLocal:AllowedRepresentationTypes must explicitly allow known representation types.");
    }

    public static IReadOnlyCollection<SecurityKey> ReadPublicSigningKeys(string publicJwks)
    {
        try
        {
            if (publicJwks.Length is 0 or > 65536) throw new FormatException();
            var jwks = new JsonWebKeySet(publicJwks);
            if (jwks.Keys.Count is 0 or > 8) throw new FormatException();
            var identifiers = new HashSet<string>(StringComparer.Ordinal);
            foreach (var key in jwks.Keys)
            {
                if (key.Kty != "RSA" || string.IsNullOrWhiteSpace(key.Kid) || !identifiers.Add(key.Kid) ||
                    (!string.IsNullOrEmpty(key.Alg) && key.Alg != SecurityAlgorithms.RsaSha256) ||
                    (!string.IsNullOrEmpty(key.Use) && key.Use != "sig") ||
                    (key.KeyOps.Count != 0 && (key.KeyOps.Count != 1 || key.KeyOps[0] != "verify")) ||
                    key.HasPrivateKey || new[] { key.D, key.P, key.Q, key.DP, key.DQ, key.QI, key.K }.Any(value => !string.IsNullOrEmpty(value)))
                    throw new FormatException();
                using var rsa = RSA.Create();
                rsa.ImportParameters(new RSAParameters
                {
                    Modulus = Base64UrlEncoder.DecodeBytes(key.N),
                    Exponent = Base64UrlEncoder.DecodeBytes(key.E)
                });
                if (rsa.KeySize < 2048) throw new FormatException();
            }
            return jwks.Keys.Cast<SecurityKey>().ToArray();
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or CryptographicException)
        {
            // Do not include the parser exception: it may contain the supplied key material.
            throw new InvalidOperationException("StsLocal:PublicJwks must contain unique, public RSA signing keys of at least 2048 bits; private keys are forbidden.");
        }
    }
}
