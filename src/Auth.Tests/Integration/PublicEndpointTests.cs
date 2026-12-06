using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace Auth.Tests.Integration;

[Trait("Category", "Integration")]
[Collection(nameof(AuthIntegrationCollection))]
public class PublicEndpointTests(AuthIntegrationFixture fixture)
{
    private readonly HttpClient _client = fixture.Factory.CreateClient();

    [Fact]
    public async Task Health_returns_ok_json()
    {
        var res = await _client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var json = await res.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("ok", doc.RootElement.GetProperty("status").GetString());
    }

    [Theory]
    [InlineData("/", "css/home-shell.css")]
    [InlineData("/Account/Login", "css/auth-entry.css")]
    [InlineData("/Account/Login", "js/auth-entry.js")]
    public async Task Page_references_the_version_of_the_asset_it_serves(string page, string asset)
    {
        var bytes = await _client.GetByteArrayAsync("/" + asset);
        var version = Convert.ToHexStringLower(SHA256.HashData(bytes))[..16];
        var html = await _client.GetStringAsync(page);
        Assert.Contains($"{asset}?v={version}\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Jwks_returns_rsa_key_set()
    {
        var res = await _client.GetAsync("/.well-known/jwks.json");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        var keys = doc.RootElement.GetProperty("keys");
        Assert.Equal(JsonValueKind.Array, keys.ValueKind);
        Assert.True(keys.GetArrayLength() >= 1);
        var k0 = keys[0];
        Assert.Equal("RSA", k0.GetProperty("kty").GetString());
        Assert.Equal("RS256", k0.GetProperty("alg").GetString());
        Assert.True(k0.TryGetProperty("n", out var n) && n.GetString()?.Length > 10);
    }

    [Fact]
    public async Task Integration_manifest_contains_expected_metadata()
    {
        var res = await _client.GetAsync("/.well-known/mercantec-auth.json");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        Assert.Equal("1.0", root.GetProperty("schema_version").GetString());
        Assert.Equal("https://test.auth.local", root.GetProperty("issuer").GetString());
        Assert.True(root.GetProperty("email_password_login_enabled").GetBoolean());
        Assert.True(root.GetProperty("mfa_supported").GetBoolean());
        Assert.True(root.GetProperty("passkey_supported").GetBoolean());
    }

    [Theory]
    [InlineData("/termsofservice")]
    [InlineData("/privacystatement")]
    public async Task Legal_pages_are_public_html(string path)
    {
        var res = await _client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("text/html", res.Content.Headers.ContentType?.MediaType ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.True(html.Length > 200);
    }

    [Fact]
    public async Task Openid_configuration_exists_and_has_core_endpoints()
    {
        var res = await _client.GetAsync("/.well-known/openid-configuration");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        Assert.True(root.GetProperty("authorization_endpoint").GetString()?.Contains("/oauth/authorize") == true);
        Assert.True(root.GetProperty("token_endpoint").GetString()?.Contains("/oauth/token") == true);
        Assert.True(root.GetProperty("jwks_uri").GetString()?.Contains("/.well-known/jwks.json") == true);
        Assert.True(root.GetProperty("userinfo_endpoint").GetString()?.Contains("/userinfo") == true);
    }
}
