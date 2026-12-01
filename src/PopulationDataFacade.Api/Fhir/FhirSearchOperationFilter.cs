using Microsoft.OpenApi.Models;
using PopulationDataFacade.Core;
using Microsoft.OpenApi.Any;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace PopulationDataFacade.Api.Fhir;

public sealed class FhirSearchOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
        => Apply(operation, context.ApiDescription.RelativePath, context.ApiDescription.HttpMethod);

    public static void Apply(OpenApiOperation operation, string? path, string? method)
    {
        var ninSearch =
            method?.Equals("POST", StringComparison.OrdinalIgnoreCase) == true &&
            path?.EndsWith("/_search", StringComparison.OrdinalIgnoreCase) == true;
        if (ninSearch)
        {
            var identifierName = path!.StartsWith("fhir/Patient/", StringComparison.OrdinalIgnoreCase)
                ? "identifier"
                : "patient.identifier";
            var properties = new Dictionary<string, OpenApiSchema>
            {
                [identifierName] = new()
                {
                    Type = "string",
                    Pattern = "^[0-9]{11}$",
                    MinLength = 11,
                    MaxLength = 11,
                    Description = "NIN sendes i form body og returneres aldri."
                }
            };
            if (path.StartsWith("fhir/Observation/", StringComparison.OrdinalIgnoreCase))
            {
                properties["code"] = new OpenApiSchema
                {
                    Type = "string",
                    Description = "Valgfritt Observation-filter: ett system|code-par eller kommaseparerte par med OR-semantikk. Hvert par må ha system og kode. FHIR-escaping med bakstrek støttes. Gjentatt code (AND) støttes ikke. Utelatt eller tom verdi gir ingen kodefiltrering.",
                    Example = new OpenApiString("http://loinc.org|18185-9,http://loinc.org|85354-9,http://loinc.org|29463-7")
                };
                properties["category"] = new OpenApiSchema
                {
                    Type = "string",
                    Description = "Valgfritt code eller system|code Observation category filter."
                };
                properties["date"] = new OpenApiSchema
                {
                    Type = "string",
                    Pattern = "^(eq|ne|gt|lt|ge|le)?[0-9]{4}-[0-9]{2}-[0-9]{2}$",
                    Description = "Valgfri FHIR date search: yyyy-MM-dd med optional eq, ne, gt, lt, ge eller le prefix."
                };
            }

            var resourceType = path.Split('/')[1];
            var includes = FhirSearchIncludes.For(resourceType);
            if (includes.Count > 0)
                properties["_include"] = new OpenApiSchema
                {
                    Type = "array",
                    Items = new OpenApiSchema
                    {
                        Type = "string",
                        Enum = includes.Select(value => (IOpenApiAny)new OpenApiString(value)).ToList()
                    },
                    Description = "Optional. Omit or leave empty to return only matching resources. Repeat _include for each related resource to return. Included resources do not count toward Bundle.total. No wildcards or recursive inclusions."
                };

            operation.RequestBody = new OpenApiRequestBody
            {
                Required = true,
                Content = new Dictionary<string, OpenApiMediaType>
                {
                    ["application/x-www-form-urlencoded"] = new()
                    {
                        Schema = new OpenApiSchema
                        {
                            Type = "object",
                            Properties = properties,
                            Required = new HashSet<string> { identifierName }
                        },
                        Encoding = includes.Count == 0 ? new() : new Dictionary<string, OpenApiEncoding>
                        {
                            ["_include"] = new() { Style = ParameterStyle.Form, Explode = true }
                        }
                    }
                }
            };
        }
    }
}
