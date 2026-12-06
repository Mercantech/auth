using System.Security.Claims;
using Auth.API.Hosting;
using Auth.API.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Auth.API.Services;

public static class LastLoginPreference
{
    private const string CookieName = "mercantec.login-method";

    public static string? Read(HttpContext http)
    {
        var value = http.Items[CookieName] as string ?? http.Request.Cookies[CookieName];
        return ClientLoginMethodCatalog.IsKnown(value) ? value!.Trim().ToLowerInvariant() : null;
    }

    public static Task OnSignedIn(CookieSignedInContext context)
    {
        Remember(context.HttpContext, context.Principal, context.Properties);
        return Task.CompletedTask;
    }

    public static Task OnValidatePrincipal(CookieValidatePrincipalContext context)
    {
        // Existing sessions can supply their preference on their next visit or logout.
        var path = context.Request.Path;
        if ((path == "/" || path.StartsWithSegments("/Account/Login") || path.StartsWithSegments("/signout"))
            && !context.Request.Cookies.ContainsKey(CookieName))
            Remember(context.HttpContext, context.Principal, context.Properties);

        return Task.CompletedTask;
    }

    private static void Remember(HttpContext http, ClaimsPrincipal? principal, AuthenticationProperties properties)
    {
        if (principal?.Identity?.IsAuthenticated != true || SignInHelper.IsMfaPending(principal)
            || properties.Items.ContainsKey(AccountLinkAuthProperties.TargetUserIdKey))
            return;

        var primaryMethod = principal.FindFirstValue(MercantecAuthClaims.LoginMethod);
        var method = primaryMethod switch
        {
            MercantecAuthClaims.LoginMethodValues.Password => ClientLoginMethodCatalog.Password.Id,
            MercantecAuthClaims.LoginMethodValues.Passkey => ClientLoginMethodCatalog.Passkey.Id,
            // These email-kind claims belong to the "microsoft" challenge. The separate
            // school tenant records its provider key "microsoft-edu" in the ticket.
            MercantecAuthClaims.LoginMethodValues.MicrosoftWork or MercantecAuthClaims.LoginMethodValues.MicrosoftSchool
                => ClientLoginMethodCatalog.Microsoft.Id,
            null => null,
            _ => ClientLoginMethodCatalog.ProviderKeyToMethodId(primaryMethod),
        };
        if (method is null) return;

        http.Response.Cookies.Append(CookieName, method, new CookieOptions
        {
            HttpOnly = true,
            Secure = http.Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            Path = http.Request.PathBase.HasValue ? http.Request.PathBase.Value : "/",
            MaxAge = TimeSpan.FromDays(90),
        });
        http.Items[CookieName] = method;
    }
}
