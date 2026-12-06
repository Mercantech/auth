using Auth.API.Hosting;
using Auth.API.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Auth.API.Pages.Account;

public sealed record EntryPasskey(string Operation, string? ReturnUrl);
public sealed record LoginChoiceGroup(LoginModel Login, IReadOnlyList<ClientLoginMethod> Methods, bool CollapseEmail = false);

public class LoginModel(RememberedEmailPreference emailPreference) : PageModel
{
    internal const string RetryEmailKey = "LoginRetryEmail";
    internal const string RetryClientKey = "LoginRetryClient";
    internal const string RetryRememberEmailKey = "LoginRetryRememberEmail";

    private static readonly ClientLoginMethod[] DisplayOrder =
    [
        ClientLoginMethodCatalog.MicrosoftEdu, ClientLoginMethodCatalog.Microsoft, ClientLoginMethodCatalog.Google,
        ClientLoginMethodCatalog.GitHub, ClientLoginMethodCatalog.Discord, ClientLoginMethodCatalog.Passkey,
        ClientLoginMethodCatalog.Password,
    ];

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Error { get; set; }

    public string? Email { get; private set; }
    public bool HasRememberedEmail { get; private set; }
    public bool RememberEmail { get; private set; }
    public bool KeepRememberedEmail { get; private set; }
    public string ClientId => LoginBrandingUrls.ClientIdFromReturnUrlOrCookie(ReturnUrl, HttpContext);

    public IReadOnlyList<ClientLoginMethod> AvailableMethods { get; private set; } = [];
    public ClientLoginMethod? RecentMethod { get; private set; }
    public bool LocalLoginEnabled => AvailableMethods.Contains(ClientLoginMethodCatalog.Password);
    public bool NeedsEmailForm => Error is "invalid" or "email_unconfirmed" or "password_reset_ok" or "confirm_ok";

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
            clientId: ClientId);

    public string ConfirmEmailSentLink =>
        LoginBrandingUrls.ConfirmEmailSent(
            ReturnUrl,
            clientId: ClientId);

    public string RegisterLink =>
        LoginBrandingUrls.Register(
            ReturnUrl,
            clientId: ClientId);

    public string ChallengeUrl(string provider, string returnUrl, string? emailKind = null)
    {
        var q = $"provider={Uri.EscapeDataString(provider)}&returnUrl={Uri.EscapeDataString(returnUrl)}";
        if (!string.IsNullOrEmpty(emailKind))
            q += $"&emailKind={Uri.EscapeDataString(emailKind)}";
        return $"{Request.PathBase}/signin/challenge?{q}";
    }

    public void OnGet()
    {
        var policy = HttpContext.GetLoginMethods();
        AvailableMethods = DisplayOrder.Where(method => policy.IsAllowed(method.Id)).ToArray();
        var lastMethodId = LastLoginPreference.Read(HttpContext);
        RecentMethod = AvailableMethods.FirstOrDefault(method => method.Id == lastMethodId);
        var retryEmail = TempData[RetryEmailKey] as string;
        var client = TempData[RetryClientKey] as string;
        var retryRememberEmail = TempData[RetryRememberEmailKey] is true;
        if (!LocalLoginEnabled) return;

        var savedEmail = emailPreference.Read(HttpContext);
        Email = savedEmail;
        HasRememberedEmail = savedEmail is not null;
        RememberEmail = HasRememberedEmail;
        if (Error == "invalid" && retryEmail is not null && client == ClientId)
        {
            Email = retryEmail;
            RememberEmail = retryRememberEmail;
        }
        KeepRememberedEmail = RememberEmail && HasRememberedEmail
            && string.Equals(Email, savedEmail, StringComparison.OrdinalIgnoreCase);
    }
}
