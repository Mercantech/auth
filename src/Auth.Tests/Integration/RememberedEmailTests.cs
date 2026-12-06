using System.Net;
using System.Text.RegularExpressions;
using Auth.API.Data;
using Auth.API.Models.Entities;
using Auth.API.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using OtpNet;

namespace Auth.Tests.Integration;

[Trait("Category", "Integration")]
[Collection(nameof(AuthIntegrationCollection))]
public class RememberedEmailTests(AuthIntegrationFixture fixture)
{
    private const string Cookie = "mercantec.remembered-email";
    private const string Password = "test-only-password";
    private static readonly WebApplicationFactoryClientOptions Browser = new()
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri("https://auth.example.test"),
    };

    [Fact]
    public async Task Opt_in_survives_signout_a_failed_retry_is_temporary_and_unchecking_forgets_the_email()
    {
        using var browser = fixture.Factory.CreateClient(Browser);
        var email = await CreateAccount();
        var first = await browser.GetStringAsync("/Account/Login");
        Assert.DoesNotContain("checked", Input(first, "rememberEmail"));
        Assert.Equal("", InputValue(first, "email"));
        using var defaultLogin = await PasswordLogin(browser, first, email);
        Assert.Equal("/", defaultLogin.Headers.Location?.OriginalString);
        var afterDefault = await SignOutAndReturn(browser);
        Assert.Equal("", InputValue(afterDefault, "email"));

        using var optIn = await PasswordLogin(browser, afterDefault, email, remember: "true");
        Assert.Equal("/", optIn.Headers.Location?.OriginalString);
        var cookie = Assert.Single(SetCookieHeaderValue.ParseList(optIn.Headers.GetValues("Set-Cookie").ToList()),
            c => c.Name == Cookie);
        Assert.Equal(TimeSpan.FromDays(90), cookie.MaxAge);
        Assert.True(cookie.HttpOnly);
        Assert.True(cookie.Secure);
        Assert.DoesNotContain(email, Uri.UnescapeDataString(cookie.Value.ToString()));

        var remembered = await SignOutAndReturn(browser);
        Assert.Equal(email, InputValue(remembered, "email"));
        Assert.Contains("checked", Input(remembered, "rememberEmail"));
        var secondAccount = await CreateAccount();
        using var unchangedChoice = await PasswordLogin(browser, remembered, secondAccount,
            remember: InputValue(remembered, "rememberEmail"));
        Assert.Equal("/", unchangedChoice.Headers.Location?.OriginalString);
        remembered = await SignOutAndReturn(browser);
        Assert.Equal(email, InputValue(remembered, "email"));

        const string other = "failed-retry@example.test";
        using var failed = await PasswordLogin(browser, remembered, other, remember: "true");
        Assert.Contains("error=invalid", failed.Headers.Location!.OriginalString);
        Assert.Equal(other, InputValue(await browser.GetStringAsync(failed.Headers.Location), "email"));
        var later = await browser.GetStringAsync("/Account/Login");
        Assert.Equal(email, InputValue(later, "email"));

        using var optOut = await PasswordLogin(browser, later, email);
        Assert.Equal("/", optOut.Headers.Location?.OriginalString);
        var forgotten = await SignOutAndReturn(browser);
        Assert.Equal("", InputValue(forgotten, "email"));
        Assert.DoesNotContain("checked", Input(forgotten, "rememberEmail"));
    }

    [Fact]
    public async Task Restricted_app_hides_email_and_anonymous_forget_form_preserves_the_original_login_request()
    {
        using var browser = fixture.Factory.CreateClient(Browser);
        var email = await CreateAccount();
        using var login = await PasswordLogin(browser, await browser.GetStringAsync("/Account/Login"), email, remember: "true");
        Assert.Equal("/", login.Headers.Location?.OriginalString);
        await SignOutAndReturn(browser);

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        db.ClientApps.Add(new ClientApp
        {
            ClientId = "email-passkey-only", Name = "Passkey", CreatedAt = DateTime.UtcNow, AllowedLoginMethods = "passkey",
        });
        await db.SaveChangesAsync();
        var restricted = await browser.GetStringAsync("/Account/Login?returnUrl=" +
            Uri.EscapeDataString("/oauth/authorize?client_id=email-passkey-only"));
        Assert.Contains("id=\"passkey-login-btn\"", restricted);
        Assert.DoesNotContain(email, restricted);
        Assert.DoesNotContain("name=\"rememberEmail\"", restricted);

        const string returnUrl = "/oauth/authorize?client_id=demo&state=memory-test&scope=openid";
        var loginUrl = "/Account/Login?returnUrl=" + Uri.EscapeDataString(returnUrl);
        var saved = await browser.GetStringAsync(loginUrl);
        Assert.Contains("form=\"forget-saved-email\"", saved);
        var form = Regex.Match(saved, """<form\b[^>]*action="/account/forget-email"[^>]*>(.*?)</form>""",
            RegexOptions.Singleline);
        Assert.True(form.Success);
        var fields = new Dictionary<string, string>
        {
            ["returnUrl"] = InputValue(form.Value, "returnUrl"),
            ["client_id"] = InputValue(form.Value, "client_id"),
        };
        Assert.Equal(returnUrl, fields["returnUrl"]);
        Assert.Equal("demo", fields["client_id"]);
        using var withoutToken = new FormUrlEncodedContent(fields);
        using var rejected = await browser.PostAsync("/account/forget-email", withoutToken);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal(email, InputValue(await browser.GetStringAsync(loginUrl), "email"));

        fields["__RequestVerificationToken"] = InputValue(form.Value, "__RequestVerificationToken");
        using var validForm = new FormUrlEncodedContent(fields);
        using var forgotten = await browser.PostAsync("/account/forget-email", validForm);
        Assert.Equal(HttpStatusCode.Redirect, forgotten.StatusCode);
        Assert.StartsWith("/Account/Login", forgotten.Headers.Location!.OriginalString);
        var next = await browser.GetStringAsync(forgotten.Headers.Location);
        Assert.Equal("", InputValue(next, "email"));
        Assert.Equal(returnUrl, InputValue(next, "returnUrl"));
        Assert.DoesNotContain("/account/forget-email", next);
    }

    [Fact]
    public async Task Opt_in_is_stored_only_after_the_second_factor_completes()
    {
        using var browser = fixture.Factory.CreateClient(Browser);
        var secret = Base32Encoding.ToString(KeyGeneration.GenerateRandomKey(20));
        var email = await CreateAccount(secret);
        var initial = await browser.GetStringAsync("/Account/Login");
        using var pending = await PasswordLogin(browser, initial, email, remember: "true");
        Assert.StartsWith("/Account/Mfa", pending.Headers.Location!.OriginalString);
        Assert.DoesNotContain(pending.Headers.GetValues("Set-Cookie"), c => c.StartsWith(Cookie + "=", StringComparison.Ordinal));
        var challenge = await browser.GetStringAsync(pending.Headers.Location);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = InputValue(challenge, "__RequestVerificationToken"),
            ["code"] = new Totp(Base32Encoding.ToBytes(secret)).ComputeTotp(),
            ["returnUrl"] = "/",
        });
        using var completed = await browser.PostAsync("/account/mfa/verify", form);
        Assert.Equal("/", completed.Headers.Location?.OriginalString);
        Assert.Equal(email, InputValue(await SignOutAndReturn(browser), "email"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Expired_or_unreadable_email_cookie_yields_an_empty_unchecked_field(bool expired)
    {
        using var browser = fixture.Factory.CreateClient(Browser);
        var protector = fixture.Factory.Services.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("Mercantec.Auth.RememberedEmail.v1").ToTimeLimitedDataProtector();
        var cookie = expired
            ? protector.Protect("expired@example.test", DateTimeOffset.UtcNow.AddMinutes(-1))
            : "damaged-cookie";
        browser.DefaultRequestHeaders.Add("Cookie", $"{Cookie}={cookie}");
        var page = await browser.GetStringAsync("/Account/Login");
        Assert.Equal("", InputValue(page, "email"));
        Assert.DoesNotContain("checked", Input(page, "rememberEmail"));
        Assert.DoesNotContain("/account/forget-email", page);
    }

    private async Task<string> CreateAccount(string? totpSecret = null)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var email = $"remember-email-{Guid.NewGuid():N}@example.test";
        var user = new User
        {
            Id = Guid.NewGuid(), Email = email, EmailConfirmed = true, DisplayName = "E-mail-test",
            CreatedAt = DateTime.UtcNow, LastLoginAt = DateTime.UtcNow,
        };
        db.Users.Add(user);
        db.LocalLogins.Add(new LocalLogin
        {
            UserId = user.Id, Email = email, PasswordHash = BCrypt.Net.BCrypt.HashPassword(Password),
            CreatedAt = DateTime.UtcNow,
        });
        if (totpSecret is not null)
            db.UserTotpMfas.Add(new UserTotpMfa
            {
                UserId = user.Id, IsEnabled = true, EnabledAtUtc = DateTime.UtcNow,
                SecretCipher = scope.ServiceProvider.GetRequiredService<TotpSecretProtector>().Protect(totpSecret),
            });
        await db.SaveChangesAsync();
        return email;
    }

    private static async Task<HttpResponseMessage> PasswordLogin(HttpClient browser, string page, string email, string? remember = null)
    {
        var fields = new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = InputValue(page, "__RequestVerificationToken"),
            ["email"] = email, ["password"] = Password, ["returnUrl"] = "/",
        };
        if (remember is not null)
            fields["rememberEmail"] = remember;
        using var form = new FormUrlEncodedContent(fields);
        return await browser.PostAsync("/signin", form);
    }

    private static async Task<string> SignOutAndReturn(HttpClient browser)
    {
        using var signout = await browser.GetAsync("/signout");
        Assert.Equal(HttpStatusCode.Redirect, signout.StatusCode);
        return await browser.GetStringAsync("/Account/Login");
    }

    private static string Input(string html, string name)
    {
        var input = Regex.Match(html, $"""<input\b[^>]*\bname="{Regex.Escape(name)}"[^>]*>""");
        Assert.True(input.Success, $"Expected a form field named {name}.");
        return input.Value;
    }

    private static string InputValue(string html, string name) =>
        WebUtility.HtmlDecode(Regex.Match(Input(html, name), @"\bvalue=""([^""]*)""").Groups[1].Value);
}
