using System.Text;
using PopulationDataFacade.Core;

namespace PopulationDataFacade.Api.Fhir;

internal static class FhirCodeSearch
{
    public static IReadOnlyList<PopulationCode>? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        var codes = new List<PopulationCode>();
        var part = new StringBuilder();
        string? system = null;

        // The form reader has already URL-decoded the value. Interpret FHIR escapes
        // here, without turning escaped commas or pipes into token separators.
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            switch (character)
            {
                case '\\':
                    if (++index == value.Length || value[index] is not ('\\' or ',' or '|' or '$'))
                        throw InvalidCode();
                    part.Append(value[index]);
                    break;
                case '|':
                    if (system is not null) throw InvalidCode();
                    system = part.ToString();
                    part.Clear();
                    break;
                case ',':
                    AddCode();
                    break;
                case '$':
                    throw InvalidCode();
                default:
                    part.Append(character);
                    break;
            }
        }

        AddCode();
        return codes;

        void AddCode()
        {
            var code = part.ToString();
            if (string.IsNullOrWhiteSpace(system) || string.IsNullOrWhiteSpace(code))
                throw InvalidCode();
            codes.Add(new PopulationCode(system, code, string.Empty));
            system = null;
            part.Clear();
        }
    }

    private static PopulationDataException InvalidCode() => new(
        PopulationErrorKind.InvalidPatientContext,
        "Code must contain comma-separated system|code tokens with non-empty system and code. " +
        "Literal commas, pipes, dollar signs and backslashes must use FHIR backslash escaping.");
}
