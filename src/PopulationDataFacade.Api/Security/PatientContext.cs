using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using PopulationDataFacade.Core;
using PopulationDataFacade.Infrastructure.Configuration;

namespace PopulationDataFacade.Api.Security;

public sealed class PatientContextOptions
{
    public const string SectionName = "PatientContext";
    public string PatientIdHmacKey { get; set; } = string.Empty;
    public Dictionary<string, SyntheticPatientOptions> TestAliases { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsNationalIdentityNumberFormat(string value) =>
        value.Length == 11 && value.All(char.IsAsciiDigit);

    public static bool IsLogicalIdFormat(string value) =>
        value.Length is >= 1 and <= 64 &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '.');

    public static bool HaveUniqueLogicalIds(IReadOnlyDictionary<string, SyntheticPatientOptions> aliases) =>
        aliases.Values.Select(patient => patient.LogicalId)
            .Distinct(StringComparer.Ordinal)
            .Count() == aliases.Count;

    public static bool LogicalIdsDoNotContainNins(IReadOnlyDictionary<string, SyntheticPatientOptions> aliases)
    {
        var nationalIdentityNumbers = aliases.Values
            .Select(patient => patient.NationalIdentityNumber)
            .ToHashSet(StringComparer.Ordinal);
        return aliases.Values.All(patient => !nationalIdentityNumbers.Contains(patient.LogicalId));
    }

    public static bool IsPatientIdHmacKeyValid(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        try
        {
            var key = Convert.FromBase64String(value);
            var valid = key.Length >= 32;
            CryptographicOperations.ZeroMemory(key);
            return valid;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

public sealed class SyntheticPatientOptions
{
    public string LogicalId { get; set; } = string.Empty;
    public string NationalIdentityNumber { get; set; } = string.Empty;
}

public interface IPatientIdPseudonymizer
{
    string CreateLogicalId(string nationalIdentityNumber);
}

public sealed class PatientIdPseudonymizer : IPatientIdPseudonymizer, IDisposable
{
    private readonly byte[] key;

    public PatientIdPseudonymizer(IOptions<PatientContextOptions> options)
    {
        if (string.IsNullOrWhiteSpace(options.Value.PatientIdHmacKey))
        {
            key = [];
            return;
        }

        try
        {
            key = Convert.FromBase64String(options.Value.PatientIdHmacKey);
        }
        catch (FormatException)
        {
            key = [];
        }
    }

    public string CreateLogicalId(string nationalIdentityNumber)
    {
        if (key.Length < 32)
            throw new InvalidOperationException(
                "PatientContext:PatientIdHmacKey must be a Base64-encoded secret of at least 32 bytes.");
        Span<byte> identifierBytes = stackalloc byte[nationalIdentityNumber.Length];
        for (var index = 0; index < nationalIdentityNumber.Length; index++)
            identifierBytes[index] = (byte)nationalIdentityNumber[index];

        Span<byte> hash = stackalloc byte[32];
        HMACSHA256.HashData(key, identifierBytes, hash);
        CryptographicOperations.ZeroMemory(identifierBytes);
        var encoded = Convert.ToBase64String(hash)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '.');
        CryptographicOperations.ZeroMemory(hash);
        return $"patient-{encoded}";
    }

    public void Dispose() => CryptographicOperations.ZeroMemory(key);
}

public sealed class PatientRequestContextFactory(
    IPatientIdPseudonymizer patientIdPseudonymizer,
    IOptions<PatientContextOptions> options,
    IOptions<DevelopmentTestModeOptions> developmentTestMode,
    IOptions<HelseIdTestTokenOptions> testTokenOptions,
    IHostEnvironment hostEnvironment,
    IOptions<FacadeAuthenticationOptions> authenticationOptions,
    StsLocalOptions stsLocalOptions)
{
    public PatientRequestContext CreateForNinSearch(
        HttpContext httpContext,
        string nationalIdentityNumber)
    {
        if (!PatientContextOptions.IsNationalIdentityNumberFormat(nationalIdentityNumber))
            throw new PopulationDataException(
                PopulationErrorKind.InvalidPatientContext,
                "The patient identifier must contain exactly 11 digits.");

        if (authenticationOptions.Value.Mode is FacadeAuthenticationMode.HelsenorgeStsLocal or FacadeAuthenticationMode.HelsenorgeSts)
        {
            if (!StsCitizenAuthorization.IsAllowed(httpContext.User, stsLocalOptions) ||
                !StsCitizenAuthorization.TryReadIdentity(httpContext.User, out var authorizedPatient, out var citizen) ||
                !string.Equals(nationalIdentityNumber, authorizedPatient, StringComparison.Ordinal))
                throw new PopulationDataException(PopulationErrorKind.Forbidden,
                    "The token does not authorize this patient search.");
            return new PatientRequestContext(
                patientIdPseudonymizer.CreateLogicalId(authorizedPatient), authorizedPatient,
                ReadSubjectToken(httpContext), httpContext.TraceIdentifier, citizen);
        }

        if (developmentTestMode.Value.Enabled)
            return CreateForConfiguredTestNin(httpContext, nationalIdentityNumber);

        if (testTokenOptions.Value.AllowAnonymousHosting && hostEnvironment.IsStaging())
            return new PatientRequestContext(
                patientIdPseudonymizer.CreateLogicalId(nationalIdentityNumber),
                nationalIdentityNumber,
                string.Empty,
                httpContext.TraceIdentifier);

        if (string.IsNullOrWhiteSpace(httpContext.User.FindFirst("sub")?.Value))
            throw new PopulationDataException(
                PopulationErrorKind.Unauthorized,
                "An authenticated HelseID subject is required.");

        return new PatientRequestContext(
            patientIdPseudonymizer.CreateLogicalId(nationalIdentityNumber),
            nationalIdentityNumber,
            ReadSubjectToken(httpContext),
            httpContext.TraceIdentifier);
    }

    private PatientRequestContext CreateForConfiguredTestNin(
        HttpContext httpContext,
        string nationalIdentityNumber)
    {
        if (!hostEnvironment.IsDevelopment())
            throw new PopulationDataException(
                PopulationErrorKind.Forbidden,
                "Anonymous NIN-based form search is available only in local Development Test mode.");

        var patient = options.Value.TestAliases.Values.SingleOrDefault(candidate =>
            string.Equals(
                candidate.NationalIdentityNumber,
                nationalIdentityNumber,
                StringComparison.Ordinal));
        if (patient is null)
            throw new PopulationDataException(
                PopulationErrorKind.NotFound,
                "The configured synthetic patient identifier was not found.");

        return new PatientRequestContext(
            patient.LogicalId,
            patient.NationalIdentityNumber,
            string.Empty,
            httpContext.TraceIdentifier);
    }

    private static string ReadSubjectToken(HttpContext httpContext)
    {
        var authorization = httpContext.Request.Headers.Authorization.ToString();
        var separator = authorization.IndexOf(' ');
        if (separator <= 0 || separator == authorization.Length - 1)
            throw new PopulationDataException(
                PopulationErrorKind.Unauthorized,
                "An incoming HelseID access token is required.");
        return authorization[(separator + 1)..];
    }
}
