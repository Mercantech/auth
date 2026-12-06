using Auth.API.Data;
using Auth.API.Security;
using Auth.API.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Auth.API.Pages.Account;

[Authorize(Policy = MfaPolicies.MfaStep)]
public class MfaModel(AuthDbContext db, ITotpMfaService totp) : PageModel
{
    [BindProperty(SupportsGet = true, Name = "returnUrl")]
    public string? ReturnUrl { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Error { get; set; }

    public bool HasPasskeys { get; private set; }
    public bool HasTotp { get; private set; }
    public string RestartLink => LoginBrandingUrls.Login(ReturnUrl,
        clientId: LoginBrandingUrls.ClientIdFromReturnUrlOrCookie(ReturnUrl, HttpContext));

    public string? ErrorMessage => Error switch
    {
        "invalid" => "Koden blev afvist. Brug den aktuelle kode fra din app.",
        "invalid_token" => "Session udløbet — log ind igen.",
        _ => null,
    };

    public async Task<IActionResult> OnGetAsync()
    {
        ReturnUrl = ResolveReturnUrl();
        if (!SignInHelper.IsMfaPending(User))
        {
            if (string.IsNullOrWhiteSpace(ReturnUrl))
                return LocalRedirect("/");
            return LocalRedirect(ReturnUrl);
        }

        ReturnUrl ??= "/";
        if (!Guid.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var userId))
            return RedirectToPage("/Account/Login");

        HasTotp = await totp.IsEnabledAsync(userId, HttpContext.RequestAborted);
        HasPasskeys = await db.UserPasskeyCredentials.AnyAsync(c => c.UserId == userId, HttpContext.RequestAborted);
        return Page();
    }

    private string? ResolveReturnUrl() =>
        ReturnUrl
        ?? Request.Query["returnUrl"].FirstOrDefault()
        ?? Request.Query["ReturnUrl"].FirstOrDefault();
}
