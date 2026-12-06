using System.Security.Claims;
using System.Text.RegularExpressions;
using Auth.API.Data;
using Auth.API.Models.Entities;
using Auth.API.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OtpNet;

namespace Auth.Tests.Integration;

[Trait("Category", "Integration")]
[Collection(nameof(AuthIntegrationCollection))]
public class AuthenticatorSetupTests(AuthIntegrationFixture fixture)
{
    [Fact]
    public async Task Security_page_keeps_pending_key_until_regeneration_and_leaves_confirmed_key_active()
    {
        using var browser = fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://auth.example.test"),
        });
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var totp = scope.ServiceProvider.GetRequiredService<ITotpMfaService>();
        var user = new User
        {
            Id = Guid.NewGuid(), DisplayName = "Authenticator-test", CreatedAt = DateTime.UtcNow, LastLoginAt = DateTime.UtcNow,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var cookies = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id.ToString())], "Cookies");
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), "Cookies");
        browser.DefaultRequestHeaders.Add("Cookie", cookies.Cookie.Name + "=" + cookies.TicketDataFormat.Protect(ticket));

        var overview = await browser.GetStringAsync("/Account/Security");
        Assert.Contains("Opsæt authenticator-app", overview);
        Assert.DoesNotContain("id=\"totp-secret\"", overview);
        Assert.Null(await totp.GetPendingSetupAsync(user.Id));

        async Task<string> PostAsync(string action, string tokenPage, string field, string value)
        {
            var token = Regex.Match(tokenPage, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
            Assert.True(token.Success);
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token.Groups[1].Value,
                [field] = value,
            });
            using var result = await browser.PostAsync("/account/mfa/totp/" + action, form);
            result.EnsureSuccessStatusCode();
            return await result.Content.ReadAsStringAsync();
        }

        var setup = await PostAsync("setup", overview, "regenerate", "0");
        var original = Assert.IsType<TotpSetupResult>(await totp.GetPendingSetupAsync(user.Id));
        Assert.Contains(original.SharedSecretBase32, setup);
        var invalid = await PostAsync("confirm", setup, "code", "invalid");
        Assert.Contains(original.SharedSecretBase32, invalid);
        Assert.Contains(original.SharedSecretBase32, await PostAsync("setup", overview, "regenerate", "0"));

        var regenerated = await PostAsync("setup", invalid, "regenerate", "1");
        var replacement = Assert.IsType<TotpSetupResult>(await totp.GetPendingSetupAsync(user.Id));
        Assert.NotEqual(original.SharedSecretBase32, replacement.SharedSecretBase32);
        var code = new Totp(Base32Encoding.ToBytes(replacement.SharedSecretBase32)).ComputeTotp();
        var confirmed = await PostAsync("confirm", regenerated, "code", code);
        Assert.Contains("Authenticator er aktiveret.", confirmed);
        Assert.Null(await totp.GetPendingSetupAsync(user.Id));

        await PostAsync("setup", regenerated, "regenerate", "1");
        Assert.True(await totp.VerifyCodeAsync(user.Id, code));
    }
}
