using System.Security.Claims;
using Auth.API.Hosting;
using Auth.API.Security;
using Auth.API.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;

namespace Auth.Tests.Unit;

public class LastLoginPreferenceTests
{
    private const string Cookie = "mercantec.login-method";
    private static readonly AuthenticationScheme Scheme = new(
        CookieAuthenticationDefaults.AuthenticationScheme, null, typeof(CookieAuthenticationHandler));

    [Theory]
    [InlineData("microsoft-work", "microsoft")]
    [InlineData("microsoft-school", "microsoft")]
    [InlineData("microsoft", "microsoft")]
    [InlineData("microsoft-edu", "microsoft_edu")]
    [InlineData("google", "google")]
    [InlineData("passkey", "passkey")]
    [InlineData("password", "password")]
    public async Task Signed_in_uses_the_primary_method_even_with_a_passkey_amr(string primary, string expected)
    {
        var http = new DefaultHttpContext();
        http.Request.Headers.Cookie = Cookie + "=github";
        var ticket = Ticket(primary, new Claim(MercantecAuthClaims.Amr, MercantecAuthClaims.AmrValues.WebAuthn));

        await LastLoginPreference.OnSignedIn(new(http, Scheme, ticket.Principal, ticket.Properties, new()));

        Assert.StartsWith($"{Cookie}={expected};", Assert.Single(http.Response.Headers.SetCookie));
        Assert.Equal(expected, LastLoginPreference.Read(http));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Pending_and_link_tickets_are_ignored_by_both_events(bool pending, bool link)
    {
        var http = new DefaultHttpContext();
        http.Request.Path = "/signout";
        var ticket = Ticket("github");
        if (pending)
            ((ClaimsIdentity)ticket.Principal.Identity!).AddClaim(new Claim(MercantecAuthClaims.MfaPending, "true"));
        if (link)
            ticket.Properties.Items[AccountLinkAuthProperties.TargetUserIdKey] = Guid.NewGuid().ToString();

        await LastLoginPreference.OnSignedIn(new(http, Scheme, ticket.Principal, ticket.Properties, new()));
        await LastLoginPreference.OnValidatePrincipal(new(http, Scheme, new(), ticket));

        Assert.False(http.Response.Headers.ContainsKey("Set-Cookie"));
        Assert.Null(LastLoginPreference.Read(http));
    }

    [Theory]
    [InlineData("/signout", null, "discord")]
    [InlineData("/Account/Login", null, "discord")]
    [InlineData("/", "google", "google")]
    [InlineData("/oauth/authorize", null, null)]
    public async Task Validation_backfills_only_a_missing_preference_on_browser_entry_points(
        string path, string? existing, string? expected)
    {
        var http = new DefaultHttpContext();
        http.Request.Path = path;
        if (existing is not null)
            http.Request.Headers.Cookie = $"{Cookie}={existing}";

        await LastLoginPreference.OnValidatePrincipal(new(http, Scheme, new(), Ticket("discord")));

        Assert.Equal(expected, LastLoginPreference.Read(http));
        if (expected is not null && existing is null)
            Assert.StartsWith($"{Cookie}={expected};", Assert.Single(http.Response.Headers.SetCookie));
        else
            Assert.False(http.Response.Headers.ContainsKey("Set-Cookie"));
    }

    private static AuthenticationTicket Ticket(string method, params Claim[] extra)
    {
        var identity = new ClaimsIdentity([new Claim(MercantecAuthClaims.LoginMethod, method), .. extra], Scheme.Name);
        return new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name);
    }
}
