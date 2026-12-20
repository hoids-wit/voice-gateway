using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace VoiceGateway;

/// <summary>
/// Adds a bearer-token security scheme to the generated OpenAPI document so
/// consumers (e.g. Open WebUI tool import) know the control API expects an
/// 'Authorization: Bearer &lt;key&gt;' header. The scheme is declared but not
/// applied as a hard requirement per-operation, because the gateway enforces
/// auth in middleware/controller logic (fail closed when unconfigured).
/// </summary>
public sealed class BearerSecuritySchemeTransformer : IOpenApiDocumentTransformer
{
    public Task TransformAsync(
        OpenApiDocument document,
        OpenApiDocumentTransformerContext context,
        CancellationToken cancellationToken)
    {
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();

        document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "opaque token",
            Description = "Shared API key for the voice gateway control API. " +
                          "Send it as 'Authorization: Bearer <ControlApi__ApiKey>'. " +
                          "The API rejects all requests when no key is configured.",
        };

        return Task.CompletedTask;
    }
}
