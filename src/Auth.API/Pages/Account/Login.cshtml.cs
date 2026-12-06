using Auth.API.Hosting;
using Auth.API.Options;
using Auth.API.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace Auth.API.Pages.Account;

public sealed record EntryPasskey(string Operation, string? ReturnUrl);

public class LoginModel(IConfiguration configuration, IOptions<AuthOptions> authOptions) : PageModel
{
    internal const string RetryEmailKey = "LoginRetryEmail";
    internal const string RetryClientKey = "LoginRetryClient";

    private ClientLoginMethodsPolicy _methods =
        ClientLoginMethodsPolicy.FromGlobalConfiguration(configuration, authOptions.Value);

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Error { get; set; }

    public string? RetryEmail { get; private set; }

    public bool PasskeyEnabled => _methods.Passkey;
    public bool LocalLoginEnabled => _methods.Password;
    public bool GoogleEnabled => _methods.Google;
    public bool MicrosoftEnabled => _methods.Microsoft;
    public bool MicrosoftEduEnabled => _methods.MicrosoftEdu;
    public bool GitHubEnabled => _methods.GitHub;
    public bool DiscordEnabled => _methods.Discord;
    public bool AnyOAuthProvider => _methods.AnyOAuthProvider;
    public bool AnyMethodEnabled => _methods.AnyMethod;

    public string? ErrorMessage => Error switch
    {
        "invalid" => "Vi kunne ikke logge dig ind. Tjek e-mail og adgangskode, og prøv igen.",
        "no_password" => "Denne konto har endnu ingen adgangskode. Brug den metode, du plejer at logge ind med.",
        "disabled" => "Kontoen er deaktiveret.",
        "local_disabled" => "Login med e-mail er slået fra for denne app.",
        "passkey" => "Passkey-login fejlede — registrér en passkey under Sikkerhed når du er logget ind.",
        "provider" => "Denne login-metode er ikke tilladt for denne app.",
        "email_unconfirmed" => "Bekræft din e-mail før du logger ind. Tjek din indbakke eller anmod om en ny bekræftelsesmail.",
        "confirm_ok" => "Din e-mail er bekræftet. Du kan nu logge ind.",
        "confirm_invalid" => "Bekræftelseslinket er ugyldigt eller udløbet.",
        "password_reset_ok" => "Adgangskoden er opdateret. Log ind med din nye adgangskode.",
        _ => null,
    };

    public string ForgotPasswordLink =>
        LoginBrandingUrls.ForgotPassword(
            ReturnUrl,
            clientId: LoginBrandingUrls.ClientIdFromReturnUrlOrCookie(ReturnUrl, HttpContext));

    public string ConfirmEmailSentLink =>
        LoginBrandingUrls.ConfirmEmailSent(
            ReturnUrl,
            clientId: LoginBrandingUrls.ClientIdFromReturnUrlOrCookie(ReturnUrl, HttpContext));

    public string RegisterLink =>
        LoginBrandingUrls.Register(
            ReturnUrl,
            clientId: LoginBrandingUrls.ClientIdFromReturnUrlOrCookie(ReturnUrl, HttpContext));

    public string ChallengeUrl(string provider, string returnUrl, string? emailKind = null)
    {
        var q = $"provider={Uri.EscapeDataString(provider)}&returnUrl={Uri.EscapeDataString(returnUrl)}";
        if (!string.IsNullOrEmpty(emailKind))
            q += $"&emailKind={Uri.EscapeDataString(emailKind)}";
        return $"{Request.PathBase}/signin/challenge?{q}";
    }

    public void OnGet()
    {
        _methods = HttpContext.GetLoginMethods();
        var email = TempData[RetryEmailKey] as string;
        var client = TempData[RetryClientKey] as string;
        if (LocalLoginEnabled && Error == "invalid" && client == LoginBrandingUrls.ClientIdFromReturnUrlOrCookie(ReturnUrl, HttpContext))
            RetryEmail = email;
    }
}
