using System.Security.Claims;
using PopulationDataFacade.Core;

namespace PopulationDataFacade.Api.Security;

public static class StsCitizenAuthorization
{
    public static bool TryReadIdentity(ClaimsPrincipal principal, out string patientNin, out CitizenIdentity? citizen)
    {
        patientNin = string.Empty;
        citizen = null;
        if (principal.Identity?.IsAuthenticated != true) return false;
        var subject = SingleClaim(principal, "sub");
        var actor = SingleClaim(principal, "act_sub");
        var type = SingleClaim(principal, "act_type");
        var details = principal.FindAll("act_type_detail").ToArray();
        if (subject is null || actor is null || string.IsNullOrWhiteSpace(type) ||
            !PatientContextOptions.IsNationalIdentityNumberFormat(subject) ||
            !PatientContextOptions.IsNationalIdentityNumberFormat(actor) || details.Length > 1 ||
            (details.Length == 1 && string.IsNullOrWhiteSpace(details[0].Value))) return false;
        patientNin = subject;
        citizen = new CitizenIdentity(actor, type, details.SingleOrDefault()?.Value);
        return true;
    }

    public static bool IsAllowed(ClaimsPrincipal principal, StsLocalOptions options)
    {
        if (!TryReadIdentity(principal, out var patientNin, out var citizen) || citizen is null) return false;
        var scopes = SingleClaim(principal, "scp");
        if (scopes is null || !scopes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Contains(options.RequiredScope, StringComparer.Ordinal) ||
            !options.RepresentationTypes.Contains(citizen.RepresentationType, StringComparer.Ordinal)) return false;

        var self = string.Equals(patientNin, citizen.ActorNationalIdentityNumber, StringComparison.Ordinal);
        return citizen.RepresentationType switch
        {
            "segselv" => self && citizen.RepresentationDetail is null or "ingen_representasjon",
            "fullmakt" => !self && citizen.RepresentationDetail is null or "fullmakt_ordinar" or "fullmakt_tildelt",
            "foreldrerepresentasjon" => !self && citizen.RepresentationDetail is null or "foreldreansvar_ordinar" or "foreldreansvar_dagligomsorg",
            _ => false
        };
    }

    internal static string? SingleClaim(ClaimsPrincipal principal, string name)
    {
        var claims = principal.FindAll(name).ToArray();
        return claims.Length == 1 ? claims[0].Value : null;
    }
}
