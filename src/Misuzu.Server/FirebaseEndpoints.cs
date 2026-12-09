using System.Text.Json;

namespace Misuzu.Server;

public sealed class FirebaseEndpoints(ServerOptions options, ILogger<FirebaseEndpoints> logger)
{
    public async Task HandleAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? "";
        if (!HttpMethods.IsPost(context.Request.Method))
        {
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }

        if (path.Equals("/v1/accounts:signInWithCustomToken", StringComparison.Ordinal))
        {
            using var document = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            var customToken = document.RootElement.TryGetProperty("token", out var token) ? token.GetString() ?? "" : "";
            logger.LogInformation("Firebase signInWithCustomToken (custom token {Token})", LocalTokens.Describe(customToken));
            await context.Response.WriteAsJsonAsync(new Dictionary<string, object>
            {
                ["kind"] = "identitytoolkit#VerifyCustomTokenResponse",
                ["idToken"] = LocalTokens.IdToken(options.LocalUserId),
                ["refreshToken"] = LocalTokens.Opaque("misuzu-refresh"),
                ["expiresIn"] = LocalTokens.LifetimeSeconds.ToString(),
                ["isNewUser"] = false,
            }, context.RequestAborted);
            return;
        }

        if (path.Equals("/v1/token", StringComparison.Ordinal))
        {
            var form = await context.Request.ReadFormAsync(context.RequestAborted);
            var refreshToken = form["refresh_token"].ToString();
            logger.LogInformation("Firebase token refresh (grant {Grant}, refresh token {Token})", form["grant_type"].ToString(), LocalTokens.Describe(refreshToken));
            await context.Response.WriteAsJsonAsync(new Dictionary<string, object>
            {
                ["access_token"] = LocalTokens.IdToken(options.LocalUserId),
                ["expires_in"] = LocalTokens.LifetimeSeconds.ToString(),
                ["token_type"] = "Bearer",
                ["refresh_token"] = string.IsNullOrEmpty(refreshToken) ? LocalTokens.Opaque("misuzu-refresh") : refreshToken,
                ["id_token"] = LocalTokens.IdToken(options.LocalUserId),
                ["user_id"] = options.LocalUserId,
                ["project_id"] = "misuzu",
            }, context.RequestAborted);
            return;
        }

        logger.LogWarning("Unhandled auth request {Method} {Path}", context.Request.Method, path);
        context.Response.StatusCode = StatusCodes.Status404NotFound;
    }
}
