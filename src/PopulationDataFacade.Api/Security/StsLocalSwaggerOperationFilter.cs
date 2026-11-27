using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace PopulationDataFacade.Api.Security;

public sealed class StsLocalSwaggerOperationFilter(string scheme = StsLocalAuthentication.Scheme) : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (context.ApiDescription.HttpMethod != "POST" ||
            context.ApiDescription.RelativePath?.EndsWith("/_search", StringComparison.Ordinal) != true) return;
        operation.Security.Add(new OpenApiSecurityRequirement
        {
            [new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = scheme }
            }] = []
        });
        operation.Responses.TryAdd("401", new OpenApiResponse { Description = "A valid STS citizen token is required." });
        operation.Responses.TryAdd("403", new OpenApiResponse { Description = "The token does not authorize this citizen search." });
        operation.Responses.TryAdd("503", new OpenApiResponse { Description = "DHG is unavailable or citizen access has not been configured." });
    }
}
