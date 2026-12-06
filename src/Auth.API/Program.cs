using Auth.API.Data;
using Auth.API.Hosting;
using Auth.API.Options;
using Auth.API.Security;
using Auth.API.Services;
using Auth.API.Services.Dokploy;
using Fido2NetLib;
using Fido2NetLib.Objects;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<StaticAssetUrls>();
builder.Services.AddSingleton<RememberedEmailPreference>();

builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection(JwtOptions.SectionName));
builder.Services.Configure<BootstrapOptions>(builder.Configuration.GetSection(BootstrapOptions.SectionName));
builder.Services.Configure<AuthOptions>(builder.Configuration.GetSection(AuthOptions.SectionName));
builder.Services.Configure<MfaOptions>(builder.Configuration.GetSection(MfaOptions.SectionName));
builder.Services.Configure<PasskeyOptions>(builder.Configuration.GetSection(PasskeyOptions.SectionName));
builder.Services.Configure<EmailOptions>(builder.Configuration.GetSection(EmailOptions.SectionName));
builder.Services.Configure<DokployOptions>(builder.Configuration.GetSection(DokployOptions.SectionName));
builder.Services.Configure<McpOptions>(builder.Configuration.GetSection(McpOptions.SectionName));

// The factory also registers AuthDbContext as a scoped service for request handlers.
builder.Services.AddDbContextFactory<AuthDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IJwtSigningService, JwtSigningService>();
builder.Services.AddSingleton<IOidcTokenService, OidcTokenService>();
builder.Services.AddSingleton<IConfigureOptions<JwtBearerOptions>, ConfigureJwtBearerOptions>();
builder.Services.AddSingleton<IReturnUrlValidator, ReturnUrlValidator>();
builder.Services.AddSingleton<ExternalOAuthTokensProtector>();
builder.Services.AddHttpClient<MicrosoftIdentityTokenRefresher>();
builder.Services.AddTransient<DokployApiKeyHandler>();
builder.Services.AddHttpClient<IDokployApiClient, DokployApiClient>((sp, client) =>
    {
        var opts = sp.GetRequiredService<IOptions<DokployOptions>>().Value;
        var baseUrl = string.IsNullOrWhiteSpace(opts.BaseUrl)
            ? "https://deploy.mags.dk/api"
            : opts.BaseUrl.TrimEnd('/') + "/";
        client.BaseAddress = new Uri(baseUrl);
        client.Timeout = TimeSpan.FromSeconds(30);
    })
    .AddHttpMessageHandler<DokployApiKeyHandler>();
builder.Services.AddScoped<IDokployProvisionService, DokployProvisionService>();
builder.Services.AddScoped<IDokployAclSyncService, DokployAclSyncService>();
builder.Services.AddScoped<IDokployAccessRequestService, DokployAccessRequestService>();
builder.Services.AddHostedService<DokployAclSyncBackgroundService>();
builder.Services.AddScoped<ITokenIssuer, TokenIssuer>();
builder.Services.AddScoped<IExternalAccountService, ExternalAccountService>();
builder.Services.AddScoped<IAccountMergeService, AccountMergeService>();
builder.Services.AddScoped<IUserDeletionService, UserDeletionService>();
builder.Services.AddScoped<IUserRoleAdminService, UserRoleAdminService>();
builder.Services.AddScoped<IClientAppAdminService, ClientAppAdminService>();
builder.Services.AddScoped<IAuthUsageTracker, AuthUsageTracker>();
builder.Services.AddScoped<ILocalAccountService, LocalAccountService>();
builder.Services.AddScoped<IMfaGateService, MfaGateService>();
builder.Services.AddScoped<ITotpMfaService, TotpMfaService>();
builder.Services.AddScoped<IPasskeyService, PasskeyService>();
builder.Services.AddScoped<IClientLoginBrandingService, ClientLoginBrandingService>();
builder.Services.AddScoped<IClientRequiredLinkService, ClientRequiredLinkService>();
builder.Services.AddScoped<IUserActionTokenService, UserActionTokenService>();
builder.Services.AddScoped<IAccountEmailService, AccountEmailService>();
builder.Services.AddSingleton<EmailTemplateRenderer>();
builder.Services.AddSingleton<EmailRateLimiter>();
builder.Services.AddScoped<LoginBrandingPageFilter>();
builder.Services.AddSingleton<TotpSecretProtector>();
builder.Services.AddMemoryCache();

builder.Services.AddSingleton<IEmailService>(sp =>
{
    var opts = sp.GetRequiredService<IOptions<EmailOptions>>().Value;
    if (!opts.Enabled || string.IsNullOrWhiteSpace(opts.SmtpHost))
        return new NoOpEmailService(sp.GetRequiredService<ILogger<NoOpEmailService>>());
    return new SmtpEmailService(sp.GetRequiredService<IOptions<EmailOptions>>(), sp.GetRequiredService<ILogger<SmtpEmailService>>());
});

var passkeySection = builder.Configuration.GetSection(PasskeyOptions.SectionName);
builder.Services.AddSingleton<IFido2>(_ =>
{
    var o = passkeySection.Get<PasskeyOptions>() ?? new PasskeyOptions();
    return new Fido2(new Fido2Configuration
    {
        ServerDomain = o.RpId,
        ServerName = o.RpName,
        Origins = new HashSet<string>(o.Origins, StringComparer.Ordinal),
    });
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddMercantecDataProtection(builder.Configuration, builder.Environment);

builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    })
    .AddCookie(options =>
    {
        options.Cookie.Name = "mercantec_auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.SlidingExpiration = true;
        options.ExpireTimeSpan = TimeSpan.FromDays(14);
        options.LoginPath = "/Account/Login";
        options.LogoutPath = "/signout";
        options.AccessDeniedPath = "/Account/AccessDenied";
        options.Events.OnSignedIn = LastLoginPreference.OnSignedIn;
        options.Events.OnValidatePrincipal = LastLoginPreference.OnValidatePrincipal;
        options.Events.OnRedirectToAccessDenied = context =>
        {
            if (SignInHelper.IsMfaPending(context.HttpContext.User))
            {
                var path = $"{context.Request.PathBase}{context.Request.Path}{context.Request.QueryString}";
                if (string.IsNullOrEmpty(path))
                    path = "/";
                var returnUrl = Uri.EscapeDataString(path);
                context.Response.Redirect($"/Account/Mfa?returnUrl={returnUrl}");
                return Task.CompletedTask;
            }

            context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        };
    })
    .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, _ => { })
    .AddScheme<AuthenticationSchemeOptions, McpApiKeyAuthenticationHandler>(
        MercantecAuthSchemes.McpApiKey,
        _ => { })
    .AddMercantecExternalLogins(builder.Configuration);

builder.Services.AddAuthorizationBuilder()
    .AddPolicy(MfaPolicies.FullSession, p => p.RequireAuthenticatedUser().AddRequirements(new MfaCompletedRequirement()))
    .AddPolicy(MfaPolicies.MfaStep, p => p.AddRequirements(new AuthenticatedRequirement()))
    .AddPolicy(AdminApiPolicies.Name, p =>
    {
        p.AddAuthenticationSchemes(
            JwtBearerDefaults.AuthenticationScheme,
            MercantecAuthSchemes.McpApiKey);
        p.RequireRole("Admin");
    });
builder.Services.AddSingleton<IAuthorizationHandler, MfaCompletedAuthorizationHandler>();
builder.Services.AddSingleton<IAuthorizationHandler, AuthenticatedAuthorizationHandler>();
builder.Services.AddAntiforgery();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddControllers();
builder.Services.AddRazorPages(options =>
{
    options.Conventions.AddFolderApplicationModelConvention("/Pages/Account", model =>
        model.Filters.Add(new ServiceFilterAttribute(typeof(LoginBrandingPageFilter))));
});

var spaOrigins = builder.Configuration.GetSection("Cors:SpaOrigins").Get<string[]>() ?? [];
var allowedDomains = builder.Configuration.GetSection("Cors:AllowedDomains").Get<string[]>() ?? [];
builder.Services.AddCors(options =>
{
    options.AddPolicy("MercantecSpa", policy =>
    {
        static string NormalizeDomain(string d) => d.Trim().Trim('.').ToLowerInvariant();

        static bool HostMatchesDomainOrSubdomain(string host, string domain)
        {
            host = host.Trim().Trim('.').ToLowerInvariant();
            domain = NormalizeDomain(domain);
            if (domain.Length == 0)
                return false;
            if (string.Equals(host, domain, StringComparison.OrdinalIgnoreCase))
                return true;
            return host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
        }

        bool IsAllowedOrigin(string origin)
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var u) || u is null)
                return false;
            if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps)
                return false;

            // Eksplicit allowlist (origin-level)
            foreach (var entry in spaOrigins)
            {
                if (string.IsNullOrWhiteSpace(entry))
                    continue;
                if (Uri.TryCreate(entry.Trim(), UriKind.Absolute, out var allowed) && allowed is not null)
                {
                    var allowedOrigin = $"{allowed.Scheme}://{allowed.Authority}";
                    var reqOrigin = $"{u.Scheme}://{u.Authority}";
                    if (string.Equals(allowedOrigin, reqOrigin, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }

            // Domæner + subdomæner (host-level)
            foreach (var d in allowedDomains)
            {
                if (string.IsNullOrWhiteSpace(d))
                    continue;
                if (HostMatchesDomainOrSubdomain(u.Host, d))
                    return true;
            }

            return false;
        }

        policy.SetIsOriginAllowed(IsAllowedOrigin)
            .AllowAnyHeader()
            .AllowAnyMethod();
    });
});

var app = builder.Build();

// Når app'en kører bag reverse proxy (TLS terminering), kommer request ofte ind som http internt.
// OAuth middleware bygger redirect_uri ud fra Request.Scheme/Host, så vi skal respektere X-Forwarded-Proto/Host.
if (!app.Environment.IsDevelopment())
{
    var forwarded = new ForwardedHeadersOptions
    {
        ForwardedHeaders = ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost,
        // Accepter flere proxy-hop (CDN -> LB -> reverse proxy).
        ForwardLimit = null,
    };

    // Default er loopback-only; ryd så vi respekterer headers fra ekstern proxy.
    forwarded.KnownProxies.Clear();
    forwarded.KnownIPNetworks.Clear();

    app.UseForwardedHeaders(forwarded);
}

await using (var scope = app.Services.CreateAsyncScope())
{
    var jwt = scope.ServiceProvider.GetRequiredService<IJwtSigningService>();
    await jwt.EnsureKeysExistAsync();
    var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
    await DbSeeder.SeedAsync(
        db,
        scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<BootstrapOptions>>(),
        scope.ServiceProvider.GetRequiredService<IWebHostEnvironment>());
}

if (!app.Environment.IsDevelopment())
    app.UseExceptionHandler("/Error", createScopeForErrors: true);

app.UseStaticFiles();
app.UseRouting();
app.UseLoginBranding();
app.UseCors("MercantecSpa");
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

// API og minimal endpoints før Blazor, ellers kan catch-all (MapRazorComponents) fange f.eks. /.well-known/jwks.json.
app.MapControllers();
app.MapAccountEndpoints();
app.MapEmailAccountEndpoints();
app.MapMfaEndpoints();
app.MapRazorPages();
app.MapRazorComponents<Auth.API.Components.App>()
    .AddInteractiveServerRenderMode();

app.Run();

/// <summary>Gør typen synlig for <c>WebApplicationFactory&lt;Program&gt;</c> i integrationstests.</summary>
public partial class Program;
