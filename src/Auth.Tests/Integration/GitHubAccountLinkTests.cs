using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Auth.API.Data;
using Auth.API.Models.Entities;
using Auth.API.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Auth.Tests.Integration;

[Trait("Category", "Integration")]
[Collection(nameof(AuthIntegrationCollection))]
public class GitHubAccountLinkTests(AuthIntegrationFixture fixture)
{
    [Fact]
    public async Task App_link_checks_session_and_origin_then_links_verified_id_and_handles_rejection()
    {
        await using var factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("OAuth:GitHub:ClientId", "test");
            builder.UseSetting("OAuth:GitHub:ClientSecret", "test");
            builder.ConfigureTestServices(services => services.PostConfigure<OAuthOptions>("GitHub", options =>
                options.Backchannel = new HttpClient(new GitHubResponses())));
        });
        var browserOptions = new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://auth.example.test"),
        };
        using var client = factory.CreateClient(browserOptions);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var owner = NewUser();
        var other = NewUser();
        db.Users.AddRange(owner, other);
        db.ExternalLogins.Add(Login(owner, "github", "314158"));
        db.ClientApps.Add(new ClientApp
        {
            ClientId = "github-link-test",
            Name = "LUP",
            CreatedAt = DateTime.UtcNow,
            RedirectUris = [new ClientAppRedirectUri { Uri = "https://lup.dk/auth/callback" }],
        });
        await db.SaveChangesAsync();
        var cookies = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);
        void SetSession(HttpClient browser, User user)
        {
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id.ToString())], "Cookies");
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), "Cookies");
            browser.DefaultRequestHeaders.Remove("Cookie");
            browser.DefaultRequestHeaders.Add("Cookie", cookies.Cookie.Name + "=" + cookies.TicketDataFormat.Protect(ticket));
        }
        const string profile = "https://lup.dk/profile?github=return#github";
        static string Start(Guid sub, string url = profile) =>
            $"/account/link/start?provider=github&expectedSub={sub}&returnUrl={Uri.EscapeDataString(url)}";
        async Task<string> Challenge(HttpClient browser, Guid sub)
        {
            using var start = await browser.GetAsync(Start(sub));
            var location = Assert.IsType<Uri>(start.Headers.Location);
            Assert.Equal("github.com", location.Host);
            return Uri.EscapeDataString(QueryHelpers.ParseQuery(location.Query)["state"].Single()!);
        }

        using var signedOut = await client.GetAsync(Start(owner.Id));
        Assert.Contains("/Account/Login", signedOut.Headers.Location?.ToString());
        SetSession(client, owner);
        using var mismatch = await client.GetAsync(Start(other.Id));
        Assert.Equal("https://lup.dk/profile?github=return&githubLinkError=account_mismatch#github", mismatch.Headers.Location?.ToString());
        using var invalid = await client.GetAsync(Start(owner.Id, "https://lup.dk.example.test/profile"));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var state = await Challenge(client, owner.Id);
        using var cancelled = await client.GetAsync("/signin-github?error=access_denied&state=" + state);
        Assert.Equal("https://lup.dk/profile?github=return&githubLinkError=cancelled#github", cancelled.Headers.Location?.ToString());
        state = await Challenge(client, owner.Id);
        SetSession(client, other);
        using var switched = await client.GetAsync("/signin-github?code=test&state=" + state);
        Assert.Equal("https://lup.dk/profile?github=return&githubLinkError=account_mismatch#github", switched.Headers.Location?.ToString());
        Assert.False(await db.ExternalLogins.AnyAsync(e => e.ProviderUserId == "314159"));
        SetSession(client, owner);
        state = await Challenge(client, owner.Id);
        using var success = await client.GetAsync("/signin-github?code=test&state=" + state);
        Assert.Equal(profile, success.Headers.Location?.ToString());
        Assert.Equal(owner.Id, (await db.ExternalLogins.SingleAsync(e => e.ProviderUserId == "314159")).UserId);
        Assert.Null((await db.ExternalLogins.AsNoTracking().SingleAsync(e => e.ProviderUserId == "314158")).LastUsedAtUtc);

        using var otherBrowser = factory.CreateClient(browserOptions);
        SetSession(otherBrowser, other);
        state = await Challenge(otherBrowser, other.Id);
        using var conflict = await otherBrowser.GetAsync("/signin-github?code=test&state=" + state);
        Assert.Equal("https://lup.dk/profile?github=return&githubLinkError=link_conflict#github", conflict.Headers.Location?.ToString());
        Assert.False(await db.ExternalLogins.AnyAsync(e => e.UserId == other.Id));
    }

    [Fact]
    public async Task Accounts_returns_only_current_users_github_rows_and_reflects_unlink_and_disabled_user()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var owner = NewUser();
        var other = NewUser();
        db.Users.AddRange(owner, other);
        db.ExternalLogins.AddRange(
            Login(owner, "github", "101"), Login(owner, "github", "102"),
            Login(owner, "google", "103"), Login(other, "github", "104"));
        await db.SaveChangesAsync();

        using var client = fixture.Factory.CreateClient();
        const string endpoint = "/api/me/github-accounts";
        using var anonymous = await client.GetAsync(endpoint);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        var issuer = scope.ServiceProvider.GetRequiredService<ITokenIssuer>();
        var (token, _, _) = await issuer.IssueTokensAsync(owner, ["User"], "test", "password");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var result = await client.GetAsync(endpoint);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.True(result.Headers.CacheControl?.NoStore);
        var profile = await result.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(owner.Id, profile.GetProperty("sub").GetGuid());
        var rows = profile.GetProperty("accounts").EnumerateArray().ToArray();
        Assert.Equal(["101", "102"], rows.Select(row => row.GetProperty("id").GetString()).Order());
        Assert.All(rows, row =>
        {
            Assert.Equal("test-login", row.GetProperty("login").GetString());
            Assert.Equal("owner@example.test", row.GetProperty("email").GetString());
            Assert.Equal(DateTimeKind.Utc, row.GetProperty("linkedAtUtc").GetDateTime().Kind);
            Assert.Equal(JsonValueKind.Null, row.GetProperty("lastUsedAtUtc").ValueKind);
        });
        await db.ExternalLogins.Where(link => link.Provider == "github" && link.UserId == owner.Id).ExecuteDeleteAsync();
        var unlinked = await client.GetFromJsonAsync<JsonElement>(endpoint);
        Assert.Empty(unlinked.GetProperty("accounts").EnumerateArray());
        owner.IsDisabled = true;
        await db.SaveChangesAsync();
        using var disabled = await client.GetAsync(endpoint);
        Assert.Equal(HttpStatusCode.Unauthorized, disabled.StatusCode);
    }

    private static User NewUser() => new()
    {
        Id = Guid.NewGuid(), DisplayName = "GitHub-test", CreatedAt = DateTime.UtcNow, LastLoginAt = DateTime.UtcNow,
    };

    private static ExternalLogin Login(User user, string provider, string id) => new()
    {
        User = user, Provider = provider, ProviderUserId = id, ProviderDisplayName = "test-login",
        ProviderEmail = "owner@example.test", LinkedAt = DateTime.UtcNow,
    };

    private sealed class GitHubResponses : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            object response = request.RequestUri?.AbsolutePath switch
            {
                "/login/oauth/access_token" => new { access_token = "test-only", token_type = "bearer" },
                "/user" => new { id = 314159, login = "test-login" },
                _ => throw new InvalidOperationException("Uventet GitHub-request"),
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(response) });
        }
    }
}
