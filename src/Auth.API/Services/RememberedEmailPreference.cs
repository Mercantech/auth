using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace Auth.API.Services;

public sealed class RememberedEmailPreference(IDataProtectionProvider dataProtection)
{
    private const string CookieName = "mercantec.remembered-email";
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(90);
    private readonly ITimeLimitedDataProtector _protector = dataProtection
        .CreateProtector("Mercantec.Auth.RememberedEmail.v1").ToTimeLimitedDataProtector();

    public string? Read(HttpContext http)
    {
        if (!http.Request.Cookies.TryGetValue(CookieName, out var value)) return null;
        try
        {
            return _protector.Unprotect(value);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }

    public void Save(HttpContext http, string email)
    {
        var options = Options(http);
        options.MaxAge = Lifetime;
        http.Response.Cookies.Append(CookieName, _protector.Protect(email, Lifetime), options);
    }

    public void Forget(HttpContext http) => http.Response.Cookies.Delete(CookieName, Options(http));

    private static CookieOptions Options(HttpContext http) => new()
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Secure = http.Request.IsHttps,
        Path = http.Request.PathBase.HasValue ? http.Request.PathBase.Value : "/",
    };
}
