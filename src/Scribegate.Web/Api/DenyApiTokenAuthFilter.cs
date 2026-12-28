using System.Security.Claims;

namespace Scribegate.Web.Api;

/// <summary>
/// Blocks requests authenticated with an API token (the <c>sg_</c> bearer scheme
/// or the git HTTP-Basic scheme) on endpoints that mint credentials or administer
/// the instance.
/// </summary>
/// <remarks>
/// API tokens are long-lived, unscoped bearer secrets intended for programmatic
/// repository access (CI, agents). Scoping is not yet implemented, so a token
/// carries the full authority of its owner. Without this gate a single leaked
/// token could mint further tokens (persistence) or reach <c>/api/v1/admin</c>
/// (reading SMTP/OIDC secrets, changing settings) — turning one leaked CI
/// credential into self-perpetuating account and instance compromise. These
/// actions therefore require an interactive session (JWT or OIDC). The interactive
/// schemes do not set <c>auth_method</c> to an <c>api_token*</c> value, so they
/// pass through untouched.
/// </remarks>
public sealed class DenyApiTokenAuthFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var authMethod = context.HttpContext.User.FindFirstValue("auth_method");
        if (authMethod is not null && authMethod.StartsWith("api_token", StringComparison.Ordinal))
            return ApiResults.Forbidden(
                "API tokens cannot perform this action.",
                "This endpoint requires an interactive session. Sign in with your account (JWT or SSO) instead of using an API token.");

        return await next(context);
    }
}
