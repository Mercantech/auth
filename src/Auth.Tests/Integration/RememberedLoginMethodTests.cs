using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Auth.API.Data;
using Auth.API.Models.Entities;
using Auth.API.Security;
using Auth.API.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OtpNet;

namespace Auth.Tests.Integration;

[Trait("Category", "Integration")]
[Collection(nameof(AuthIntegrationCollection))]
public class RememberedLoginMethodTests(AuthIntegrationFixture fixture)
{
    private const string Preference = "mercantec.login-method=";
    private const string Alternatives = "Andre loginmuligheder";
    private const string PasswordField = "id=\"password\"";
    private const string PasskeyButton = "id=\"passkey-login-btn\"";
    private const string TestPassword = "test-only-password";
    private static readonly WebApplicationFactoryClientOptions Browser = new()
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri("https://auth.example.test"),
    };

    [Fact]
    public async Task Successful_password_login_is_offered_first_after_signout_and_respects_app_policy()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var app = new ClientApp
        {
            ClientId = "remembered-method-passkey-only", Name = "Passkey-test",
            CreatedAt = DateTime.UtcNow, AllowedLoginMethods = "passkey",
        };
        db.ClientApps.Add(app);
        var user = await CreatePasswordUser(db);

        using var browser = fixture.Factory.CreateClient(Browser);
        var firstVisit = await browser.GetStringAsync("/Account/Login");
        Assert.DoesNotContain("Senest brugt", firstVisit);
        Assert.Contains(PasswordField, firstVisit);
        Assert.Contains(PasskeyButton, firstVisit);

        using var login = await SignIn(browser, firstVisit, user.Email!, TestPassword);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.Equal("/", login.Headers.Location?.OriginalString);
        Assert.Contains(login.Headers.GetValues("Set-Cookie"), c => c.StartsWith(Preference + "password;", StringComparison.Ordinal));
        using var signout = await browser.GetAsync("/signout");
        Assert.Equal(HttpStatusCode.Redirect, signout.StatusCode);
        using var account = await browser.GetAsync("/Account/Security");
        Assert.Equal(HttpStatusCode.Redirect, account.StatusCode);

        var nextVisit = await browser.GetStringAsync("/Account/Login");
        var sections = nextVisit.Split(Alternatives);
        Assert.Equal(2, sections.Length);
        Assert.Contains("Senest brugt", sections[0]);
        Assert.Contains(PasswordField, sections[0]);
        Assert.DoesNotContain(PasskeyButton, sections[0]);
        Assert.Contains(PasskeyButton, sections[1]);
        Assert.DoesNotContain(PasswordField, sections[1]);

        var returnUrl = Uri.EscapeDataString($"/oauth/authorize?client_id={app.ClientId}");
        var restricted = await browser.GetStringAsync("/Account/Login?ReturnUrl=" + returnUrl);
        Assert.DoesNotContain("Senest brugt", restricted);
        Assert.DoesNotContain(PasswordField, restricted);
        Assert.Contains(PasskeyButton, restricted);
    }

    [Fact]
    public async Task A_failed_password_attempt_keeps_the_previously_used_school_account_first()
    {
        await using var factory = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?> { ["OAuth:MicrosoftEDU:ClientId"] = "school-method-test" })));
        using var browser = factory.CreateClient(Browser);
        browser.DefaultRequestHeaders.Add("Cookie", Preference + "microsoft_edu");
        var firstVisit = await browser.GetStringAsync("/Account/Login");
        using var attempt = await SignIn(browser, firstVisit, "missing-method-test@example.test", "wrong-password");
        Assert.Equal(HttpStatusCode.Redirect, attempt.StatusCode);
        Assert.Contains("error=invalid", attempt.Headers.Location!.OriginalString);
        Assert.DoesNotContain(attempt.Headers.GetValues("Set-Cookie"), c => c.StartsWith(Preference, StringComparison.Ordinal));
        var retry = await browser.GetStringAsync(attempt.Headers.Location);
        var sections = retry.Split(Alternatives);
        Assert.Equal(2, sections.Length);
        Assert.Contains("provider=microsoft-edu&amp;", sections[0]);
        Assert.DoesNotContain("provider=microsoft-edu&amp;", sections[1]);
        Assert.Contains(PasswordField, sections[1]);
        Assert.Matches("<details[^>]*\\bopen[^>]*>\\s*<summary[^>]*>Andre loginmuligheder", retry);
    }

    [Fact]
    public async Task Pending_password_login_is_remembered_only_after_the_second_factor_succeeds()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var user = await CreatePasswordUser(db);
        var secret = Base32Encoding.ToString(KeyGeneration.GenerateRandomKey(20));
        db.UserTotpMfas.Add(new UserTotpMfa
        {
            UserId = user.Id, IsEnabled = true, EnabledAtUtc = DateTime.UtcNow,
            SecretCipher = scope.ServiceProvider.GetRequiredService<TotpSecretProtector>().Protect(secret),
        });
        await db.SaveChangesAsync();

        using var browser = fixture.Factory.CreateClient(Browser);
        var page = await browser.GetStringAsync("/Account/Login");
        using var pending = await SignIn(browser, page, user.Email!, TestPassword);
        Assert.Equal(HttpStatusCode.Redirect, pending.StatusCode);
        Assert.StartsWith("/Account/Mfa", pending.Headers.Location!.OriginalString);
        Assert.DoesNotContain(pending.Headers.GetValues("Set-Cookie"), c => c.StartsWith(Preference, StringComparison.Ordinal));
        var mfa = await browser.GetStringAsync(pending.Headers.Location);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = TokenFrom(mfa),
            ["code"] = new Totp(Base32Encoding.ToBytes(secret)).ComputeTotp(),
            ["returnUrl"] = "/",
        });
        using var complete = await browser.PostAsync("/account/mfa/verify", form);
        Assert.Equal("/", complete.Headers.Location?.OriginalString);
        Assert.Contains(complete.Headers.GetValues("Set-Cookie"), c => c.StartsWith(Preference + "password;", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("microsoft-edu", "microsoft_edu")]
    [InlineData(MercantecAuthClaims.LoginMethodValues.MicrosoftSchool, "microsoft")]
    [InlineData(MercantecAuthClaims.LoginMethodValues.MicrosoftWork, "microsoft")]
    public async Task Signing_out_of_an_existing_session_remembers_the_original_Microsoft_provider(
        string loginMethod, string expectedMethod)
    {
        using var browser = fixture.Factory.CreateClient(Browser);
        var cookies = fixture.Factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);
        var identity = new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new Claim(MercantecAuthClaims.LoginMethod, loginMethod),
        ], CookieAuthenticationDefaults.AuthenticationScheme);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), CookieAuthenticationDefaults.AuthenticationScheme);
        browser.DefaultRequestHeaders.Add("Cookie", cookies.Cookie.Name + "=" + cookies.TicketDataFormat.Protect(ticket));
        using var signout = await browser.GetAsync("/signout");
        Assert.Equal(HttpStatusCode.Redirect, signout.StatusCode);
        Assert.Contains(signout.Headers.GetValues("Set-Cookie"), c =>
            c.StartsWith(Preference + expectedMethod + ";", StringComparison.Ordinal));
    }

    private static async Task<User> CreatePasswordUser(AuthDbContext db)
    {
        var user = new User
        {
            Id = Guid.NewGuid(), Email = $"remember-{Guid.NewGuid():N}@example.test", EmailConfirmed = true,
            DisplayName = "Loginmetode-test", CreatedAt = DateTime.UtcNow, LastLoginAt = DateTime.UtcNow,
        };
        db.Users.Add(user);
        db.LocalLogins.Add(new LocalLogin
        {
            UserId = user.Id, Email = user.Email, PasswordHash = BCrypt.Net.BCrypt.HashPassword(TestPassword),
            CreatedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();
        return user;
    }

    private static async Task<HttpResponseMessage> SignIn(HttpClient browser, string page, string email, string password)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = TokenFrom(page),
            ["email"] = email, ["password"] = password, ["returnUrl"] = "/",
        });
        return await browser.PostAsync("/signin", form);
    }

    private static string TokenFrom(string page)
    {
        var token = Regex.Match(page, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""");
        Assert.True(token.Success);
        return token.Groups[1].Value;
    }
}
