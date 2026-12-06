using Auth.API.Security;
using Auth.API.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using System.Security.Claims;

namespace Auth.API.Pages.Account;

[Authorize(Policy = MfaPolicies.FullSession)]
public class SecurityModel(
    ITotpMfaService totp,
    IPasskeyService passkeys) : PageModel
{
    public bool TotpEnabled { get; private set; }
    public bool HasPasskeys => Passkeys.Count > 0;
    public string? SetupSecret { get; private set; }
    public string? SetupUri { get; private set; }
    public string? SetupQrDataUrl { get; private set; }
    public IReadOnlyList<PasskeyListItem> Passkeys { get; private set; } = [];
    public string? BannerMessage { get; private set; }
    public string? BannerError { get; private set; }

    public async Task<IActionResult> OnGetAsync(
        string? handler,
        string? totp_enabled,
        string? totp_disabled,
        string? passkey_removed,
        string? passkey_added,
        string? setup,
        string? error)
    {
        if (string.Equals(handler, "RegenerateTotp", StringComparison.OrdinalIgnoreCase))
            return RedirectToPage();
        BannerMessage = totp_enabled == "1" ? "Authenticator er aktiveret."
            : totp_disabled == "1" ? "Authenticator er deaktiveret."
            : passkey_removed == "1" ? "Passkey fjernet."
            : passkey_added == "1" ? "Din passkey er tilføjet."
            : null;

        BannerError = error switch
        {
            "totp_confirm" => "Koden blev ikke godkendt. Prøv den nyeste kode fra din authenticator-app.",
            "totp_disable" => "Koden blev ikke godkendt. Din authenticator er stadig aktiv.",
            "totp_disable_passkey" => "Din passkey blev ikke godkendt. Din authenticator er stadig aktiv.",
            "invalid_token" => "Ugyldig session.",
            _ => null,
        };

        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return RedirectToPage("/Account/Login");

        TotpEnabled = await totp.IsEnabledAsync(userId);
        Passkeys = await passkeys.ListForUserAsync(userId);

        if (!TotpEnabled && (setup == "1" || error == "totp_confirm") &&
            await totp.GetPendingSetupAsync(userId) is { } pendingSetup)
        {
            ApplySetup(pendingSetup);
        }

        return Page();
    }

    private void ApplySetup(TotpSetupResult setup)
    {
        SetupSecret = setup.SharedSecretBase32;
        SetupUri = setup.AuthenticatorUri;
        SetupQrDataUrl = TotpQrCodeHelper.ToPngDataUrl(setup.AuthenticatorUri);
    }
}
