using System.Net;
using System.Text.RegularExpressions;
using Auth.API.Data;
using Auth.API.Models.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Auth.Tests.Integration;

[Trait("Category", "Integration")]
[Collection(nameof(AuthIntegrationCollection))]
public class LoginBrandingTests(AuthIntegrationFixture fixture)
{
    private readonly HttpClient _client = fixture.Factory.CreateClient();

    [Fact]
    public async Task Failed_password_login_restores_only_the_email_on_the_first_retry()
    {
        using var client = fixture.Factory.CreateClient(new() { AllowAutoRedirect = false });
        const string email = "ui-retry@example.test";
        const string password = "incorrect-test-password";
        const string returnUrl = "/oauth/authorize?client_id=demo&state=ui-retry";
        var page = await client.GetStringAsync("/Account/Login?ReturnUrl=" + Uri.EscapeDataString(returnUrl));
        var token = Regex.Match(page, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""");
        Assert.True(token.Success);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token.Groups[1].Value,
            ["email"] = email,
            ["password"] = password,
            ["returnUrl"] = returnUrl,
        });
        var response = await client.PostAsync("/signin", form);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!.ToString();
        Assert.Contains("error=invalid", location, StringComparison.Ordinal);
        Assert.DoesNotContain("example.test", location, StringComparison.Ordinal);
        var retry = WebUtility.HtmlDecode(await client.GetStringAsync(location));
        Assert.Contains($"value=\"{email}\"", retry, StringComparison.Ordinal);
        Assert.Contains($"name=\"returnUrl\" value=\"{returnUrl}\"", retry, StringComparison.Ordinal);
        Assert.DoesNotContain(password, retry, StringComparison.Ordinal);
        var reload = await client.GetStringAsync(location);
        Assert.DoesNotContain(email, reload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Login_with_only_school_microsoft_allowed_offers_the_school_account()
    {
        await using var factory = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?> { ["OAuth:MicrosoftEDU:ClientId"] = "school-ui-test" })));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var app = new ClientApp
        {
            Id = Guid.NewGuid(),
            ClientId = "school-only-ui-test",
            Name = "Skolemail",
            AllowedLoginMethods = "microsoft_edu",
            CreatedAt = DateTime.UtcNow,
        };
        db.ClientApps.Add(app);
        await db.SaveChangesAsync();

        using var client = factory.CreateClient();
        var returnUrl = Uri.EscapeDataString($"/oauth/authorize?client_id={app.ClientId}");
        var html = await client.GetStringAsync($"/Account/Login?ReturnUrl={returnUrl}");

        Assert.Contains("/signin/challenge?provider=microsoft-edu&amp;returnUrl=", html, StringComparison.Ordinal);
        Assert.DoesNotContain("/signin/challenge?provider=microsoft&amp;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"passkey-login-btn\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"password\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Login_with_oauth_returnUrl_and_mercanlink_theme_renders_theme_markup()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var app = await db.ClientApps.FirstOrDefaultAsync(c => c.ClientId == "demo");
        if (app is not null)
        {
            app.LoginThemeId = "mercanlink";
            await db.SaveChangesAsync();
        }

        var returnUrl = Uri.EscapeDataString("/oauth/authorize?client_id=demo&redirect_uri=http://localhost:5155/oauth/callback&response_type=code");
        var res = await _client.GetAsync($"/Account/Login?ReturnUrl={returnUrl}&client_id=demo");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("data-login-theme=\"mercanlink\"", html, StringComparison.Ordinal);
        Assert.Contains("/themes/mercanlink.css", html, StringComparison.Ordinal);
        Assert.Contains("Mercanlink", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Login_with_oauth_returnUrl_and_gf2learn_theme_renders_theme_markup()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var app = await db.ClientApps.FirstOrDefaultAsync(c => c.ClientId == "demo");
        if (app is not null)
        {
            app.LoginThemeId = "gf2learn";
            await db.SaveChangesAsync();
        }

        var returnUrl = Uri.EscapeDataString("/oauth/authorize?client_id=demo&redirect_uri=http://localhost:5155/oauth/callback&response_type=code");
        var res = await _client.GetAsync($"/Account/Login?ReturnUrl={returnUrl}&client_id=demo");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("data-login-theme=\"gf2learn\"", html, StringComparison.Ordinal);
        Assert.Contains("/themes/gf2learn.css", html, StringComparison.Ordinal);
        Assert.Contains("GF2 Learn", html, StringComparison.Ordinal);
        Assert.Contains("Grundforløb 2 programmering", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Login_with_oauth_returnUrl_and_uptimedaddy_theme_renders_theme_markup()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var app = await db.ClientApps.FirstOrDefaultAsync(c => c.ClientId == "demo");
        if (app is not null)
        {
            app.LoginThemeId = "uptimedaddy";
            await db.SaveChangesAsync();
        }

        var returnUrl = Uri.EscapeDataString("/oauth/authorize?client_id=demo&redirect_uri=http://localhost:5155/oauth/callback&response_type=code");
        var res = await _client.GetAsync($"/Account/Login?ReturnUrl={returnUrl}&client_id=demo");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("data-login-theme=\"uptimedaddy\"", html, StringComparison.Ordinal);
        Assert.Contains("/themes/uptimedaddy.css", html, StringComparison.Ordinal);
        Assert.Contains("Uptime Daddy", html, StringComparison.Ordinal);
    }
}
