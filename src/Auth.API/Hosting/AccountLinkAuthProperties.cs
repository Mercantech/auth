using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.WebUtilities;

namespace Auth.API.Hosting;

/// <summary>Nøgler i <see cref="Microsoft.AspNetCore.Authentication.AuthenticationProperties"/> under OAuth-account-linking.</summary>
public static class AccountLinkAuthProperties
{
    /// <summary>Når sat (bruger-GUID), kører callback <see cref="Auth.API.Services.IExternalAccountService.LinkExternalToUserAsync"/> i stedet for find/opret.</summary>
    public const string TargetUserIdKey = "mercantec.account_link_target_user_id";
    public const string AppReturnUrlKey = "mercantec.github_link_app_return_url";

    public static string AppErrorUrl(string returnUrl, string error) =>
        QueryHelpers.AddQueryString(returnUrl, "githubLinkError", error);

    public static bool TryReturnAppError(HttpResponse response, AuthenticationProperties? properties, string error)
    {
        if (properties?.Items.TryGetValue(AppReturnUrlKey, out var url) != true || string.IsNullOrEmpty(url))
            return false;

        response.Redirect(AppErrorUrl(url, error));
        return true;
    }
}
