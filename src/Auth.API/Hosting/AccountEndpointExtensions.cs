using Auth.API.Data;
using Auth.API.Models;
using Auth.API.Models.Entities;
using Auth.API.Pages.Account;
using Auth.API.Options;
using Auth.API.Security;
using Auth.API.Services;
using Auth.API.Services.Dokploy;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System.Security.Claims;

namespace Auth.API.Hosting;

public static class AccountEndpointExtensions
{
    public static WebApplication MapAccountEndpoints(this WebApplication app)
    {
        app.MapGet("/signin/challenge", ChallengeExternalLoginAsync).AllowAnonymous();

        app.MapGet("/account/link/start", StartAccountLinkAsync).RequireAuthorization(MfaPolicies.FullSession);

        app.MapPost("/account/link/remove", RemoveAccountLinkAsync).RequireAuthorization(MfaPolicies.FullSession);

        app.MapPost("/signin", HandleSignInAsync)
            .AllowAnonymous()
            .DisableAntiforgery();

        app.MapPost("/account/forget-email", ForgetEmailAsync)
            .AllowAnonymous()
            .DisableAntiforgery();

        app.MapPost("/signup", HandleSignUpAsync)
            .AllowAnonymous()
            .DisableAntiforgery();

        app.MapPost("/account/password/set", HandleSetPasswordAsync)
            .RequireAuthorization(MfaPolicies.FullSession)
            .DisableAntiforgery();

        app.MapPost("/account/dokploy/provision", HandleDokployProvisionAsync)
            .RequireAuthorization(MfaPolicies.FullSession)
            .DisableAntiforgery();

        app.MapPost("/account/dokploy/reset-password", HandleDokployResetPasswordAsync)
            .RequireAuthorization(MfaPolicies.FullSession)
            .DisableAntiforgery();

        app.MapGet("/signout", async (HttpContext ctx, IReturnUrlValidator urls, IClientLoginBrandingService branding, string? returnUrl) =>
            {
                await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                branding.ClearClientCookie(ctx);
                if (string.IsNullOrWhiteSpace(returnUrl))
                    return Results.LocalRedirect("/");
                if (!urls.IsSafePostLogoutRedirectUrl(returnUrl, ctx.Request))
                    return Results.LocalRedirect("/");
                if (returnUrl.StartsWith('/') && !returnUrl.StartsWith("//", StringComparison.Ordinal))
                    return Results.LocalRedirect(returnUrl);
                return Results.Redirect(returnUrl);
            })
            .AllowAnonymous();

        return app;
    }

    private static Task<IResult> ChallengeExternalLoginAsync(
        HttpContext ctx,
        string provider,
        string? returnUrl,
        string? emailKind,
        IReturnUrlValidator urls,
        IConfiguration config) =>
        OAuthChallengeCoreAsync(ctx, provider, returnUrl, emailKind, urls, config, attachAccountLinkTarget: false);

    private static Task<IResult> StartAccountLinkAsync(
        HttpContext ctx,
        string provider,
        string? returnUrl,
        string? emailKind,
        Guid? expectedSub,
        AuthDbContext db,
        IReturnUrlValidator urls,
        IConfiguration config) =>
        expectedSub is { } subject
            ? StartGitHubAppLinkAsync(ctx, provider, returnUrl, subject, db, config)
            : OAuthChallengeCoreAsync(ctx, provider, returnUrl, emailKind, urls, config, attachAccountLinkTarget: true);

    private static async Task<IResult> StartGitHubAppLinkAsync(
        HttpContext ctx, string provider, string? returnUrl, Guid expectedSub, AuthDbContext db, IConfiguration config)
    {
        if (!string.Equals(provider, "github", StringComparison.OrdinalIgnoreCase)
            || !Uri.TryCreate(returnUrl, UriKind.Absolute, out var destination)
            || (destination.Scheme != Uri.UriSchemeHttps && !(destination.Scheme == Uri.UriSchemeHttp && destination.IsLoopback))
            || destination.UserInfo.Length != 0)
            return Results.BadRequest("Ugyldig GitHub-returadresse.");

        var origin = destination.GetLeftPart(UriPartial.Authority);
        var registered = await db.ClientAppRedirectUris.AnyAsync(
            r => r.ClientApp.IsActive && (r.Uri == origin || r.Uri.StartsWith(origin + "/")), ctx.RequestAborted);
        if (!registered)
            return Results.BadRequest("Appens returadresse er ikke registreret.");

        var target = destination.AbsoluteUri;
        if (!Guid.TryParse(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier), out var current) || current != expectedSub)
            return Results.Redirect(AccountLinkAuthProperties.AppErrorUrl(target, "account_mismatch"));
        if (string.IsNullOrWhiteSpace(config["OAuth:GitHub:ClientId"]))
            return Results.Redirect(AccountLinkAuthProperties.AppErrorUrl(target, "provider_error"));

        var properties = new AuthenticationProperties { RedirectUri = target };
        properties.Items[AccountLinkAuthProperties.TargetUserIdKey] = current.ToString("D");
        properties.Items[AccountLinkAuthProperties.AppReturnUrlKey] = target;
        OAuthEmailKindCookie.Append(ctx, OAuthEmailKindCookie.ParseQuery(null));
        return Results.Challenge(properties, ["GitHub"]);
    }

    /// <summary>Delt OAuth-challenge til login og eksplicit kontolinking.</summary>
    private static async Task<IResult> OAuthChallengeCoreAsync(
        HttpContext ctx,
        string provider,
        string? returnUrl,
        string? emailKind,
        IReturnUrlValidator urls,
        IConfiguration config,
        bool attachAccountLinkTarget)
    {
        returnUrl = string.IsNullOrWhiteSpace(returnUrl)
            ? (attachAccountLinkTarget ? "/Account/LinkedAccounts" : "/")
            : returnUrl!;
        if (!urls.IsSafePostLoginReturnUrl(returnUrl, ctx.Request))
            return Results.BadRequest("Ugyldig returnUrl.");

        var providerKey = provider.Trim().ToLowerInvariant();
        if (!attachAccountLinkTarget)
        {
            var methodId = ClientLoginMethodCatalog.ProviderKeyToMethodId(providerKey);
            if (methodId is null
                || !await ClientLoginMethodsHttpExtensions.IsLoginMethodAllowedAsync(ctx, methodId, returnUrl, ctx.RequestAborted))
            {
                return Results.Redirect(BrandedLogin(ctx, returnUrl, "provider"));
            }
        }

        var redirectUri = returnUrl.StartsWith("/", StringComparison.Ordinal)
            ? $"{ctx.Request.Scheme}://{ctx.Request.Host}{ctx.Request.PathBase}{returnUrl}"
            : returnUrl;
        var props = new AuthenticationProperties { RedirectUri = redirectUri };

        if (attachAccountLinkTarget
            && Guid.TryParse(ctx.User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var me))
        {
            props.Items[AccountLinkAuthProperties.TargetUserIdKey] = me.ToString("D");
        }

        var scheme = providerKey switch
        {
            "google" when !string.IsNullOrEmpty(config["OAuth:Google:ClientId"]) => GoogleDefaults.AuthenticationScheme,
            "microsoft" when MicrosoftOAuthConfiguration.IsConfigured(config, MicrosoftOAuthConfiguration.WorkSection) =>
                MercantecAuthSchemes.MicrosoftWork,
            "microsoft-edu" or "microsoftedu"
                when MicrosoftOAuthConfiguration.IsConfigured(config, MicrosoftOAuthConfiguration.EduSection) =>
                MercantecAuthSchemes.MicrosoftEdu,
            "github" when !string.IsNullOrEmpty(config["OAuth:GitHub:ClientId"]) => "GitHub",
            "discord" when !string.IsNullOrEmpty(config["OAuth:Discord:ClientId"]) => "Discord",
            _ => null,
        };

        if (scheme is null)
            return Results.BadRequest("Provider ikke konfigureret.");

        var emailKindForCookie = providerKey is "microsoft-edu" or "microsoftedu" && string.IsNullOrWhiteSpace(emailKind)
            ? "school"
            : emailKind;
        OAuthEmailKindCookie.Append(ctx, OAuthEmailKindCookie.ParseQuery(emailKindForCookie));
        return Results.Challenge(props, [scheme]);
    }

    private static async Task<IResult> RemoveAccountLinkAsync(
        HttpContext ctx,
        IAntiforgery antiforgery,
        IExternalAccountService accounts,
        IReturnUrlValidator urls)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(ctx);
        }
        catch
        {
            return Results.Redirect("/Account/LinkedAccounts?error=invalid_token");
        }

        var form = await ctx.Request.ReadFormAsync();
        var ru = string.IsNullOrWhiteSpace(form["returnUrl"].ToString()) ? "/Account/LinkedAccounts" : form["returnUrl"].ToString();
        if (!urls.IsSafePostLoginReturnUrl(ru, ctx.Request))
            ru = "/Account/LinkedAccounts";

        if (!Guid.TryParse(form["id"].ToString(), out var externalLoginId)
            || !Guid.TryParse(ctx.User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId))
            return RedirectWithQuery(ru, "error=invalid");

        var result = await accounts.UnlinkExternalLoginAsync(userId, externalLoginId, ctx.RequestAborted);
        var q = result switch
        {
            UnlinkExternalLoginResult.Success => "unlinked=1",
            UnlinkExternalLoginResult.NotFound => "error=not_found",
            UnlinkExternalLoginResult.CannotRemoveLastLoginMethod => "error=last_login",
            _ => "error=unknown",
        };

        return RedirectWithQuery(ru, q);
    }

    private static IResult RedirectWithQuery(string returnUrl, string queryPair)
    {
        var sep = returnUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        var target = $"{returnUrl}{sep}{queryPair}";
        return Results.Redirect(target, permanent: false);
    }

    private static async Task<IResult> ForgetEmailAsync(
        HttpContext ctx, IAntiforgery antiforgery, RememberedEmailPreference preference, IReturnUrlValidator urls)
    {
        if (!await antiforgery.IsRequestValidAsync(ctx)) return Results.BadRequest();

        var form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
        var returnUrl = form["returnUrl"].ToString();
        if (returnUrl.Length > 0 && !urls.IsSafePostLoginReturnUrl(returnUrl, ctx.Request))
            return Results.BadRequest();

        preference.Forget(ctx);
        var login = LoginBrandingUrls.Login(returnUrl, clientId: form["client_id"].ToString());
        return Results.LocalRedirect($"{ctx.Request.PathBase}{login}");
    }

    private static async Task<IResult> HandleSignInAsync(
        HttpContext ctx,
        IAntiforgery antiforgery,
        AuthDbContext db,
        ILocalAccountService localAccounts,
        RememberedEmailPreference emailPreference,
        IMfaGateService mfaGate,
        IOptions<MfaOptions> mfaOptions,
        IReturnUrlValidator returnUrlValidator)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(ctx);
        }
        catch
        {
            return Results.Redirect(BrandedLogin(ctx, null, "invalid"));
        }

        var form = await ctx.Request.ReadFormAsync();
        var email = form["email"].ToString();
        var password = form["password"].ToString();
        var returnUrl = string.IsNullOrWhiteSpace(form["returnUrl"].ToString()) ? "/" : form["returnUrl"].ToString();

        if (!returnUrlValidator.IsSafePostLoginReturnUrl(returnUrl, ctx.Request))
            return Results.Redirect(BrandedLogin(ctx, returnUrl, "invalid"));

        if (!await ClientLoginMethodsHttpExtensions.IsLoginMethodAllowedAsync(
                ctx, ClientLoginMethodCatalog.Password.Id, returnUrl, ctx.RequestAborted))
            return Results.Redirect(BrandedLogin(ctx, returnUrl, "provider"));

        if (!ctx.RequestServices.GetRequiredService<IOptions<AuthOptions>>().Value.EnableEmailPasswordLogin)
            return Results.Redirect(BrandedLogin(ctx, returnUrl, "local_disabled"));

        email = email.Trim();
        var sameAddress = string.Equals(emailPreference.Read(ctx), email, StringComparison.OrdinalIgnoreCase);
        var choice = form["rememberEmail"].ToString();
        var rememberEmail = choice == "true" || (choice == "keep" && sameAddress);
        if (!rememberEmail && sameAddress)
            emailPreference.Forget(ctx);

        var user = await localAccounts.FindUserForPasswordSignInAsync(email, ctx.RequestAborted);
        if (user is null)
            return RetryPasswordLogin(ctx, returnUrl, email, rememberEmail);

        if (user.LocalLogin is null)
            return Results.Redirect(BrandedLogin(ctx, returnUrl, "no_password"));

        if (!BCrypt.Net.BCrypt.Verify(password, user.LocalLogin.PasswordHash))
            return RetryPasswordLogin(ctx, returnUrl, email, rememberEmail);

        if (!user.EmailConfirmed)
            return Results.Redirect(BrandedLogin(ctx, returnUrl, "email_unconfirmed"));

        if (user.IsDisabled)
            return Results.Redirect(BrandedLogin(ctx, returnUrl, "disabled"));

        var roles = user.UserRoles.Select(ur => ur.Role!.Name).ToList();
        await db.Users
            .Where(u => u.Id == user.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastLoginMethod, MercantecAuthClaims.LoginMethodValues.Password));
        await ctx.RequestServices.GetRequiredService<IAuthUsageTracker>()
            .RecordPasswordLoginAsync(user.Id);

        var mfaUrl = await SignInHelper.EstablishSessionAfterPrimaryAuthAsync(
            ctx,
            user,
            roles,
            MercantecAuthClaims.LoginMethodValues.Password,
            returnUrl,
            mfaGate,
            mfaOptions,
            [MercantecAuthClaims.AmrValues.Password],
            emailToRemember: rememberEmail ? email : null);
        if (mfaUrl is not null)
            return Results.Redirect(mfaUrl);

        return returnUrl.StartsWith("/", StringComparison.Ordinal)
            ? Results.LocalRedirect(returnUrl)
            : Results.Redirect(returnUrl);
    }

    private static async Task<IResult> HandleSignUpAsync(
        HttpContext ctx,
        IAntiforgery antiforgery,
        AuthDbContext db,
        ILocalAccountService localAccounts,
        IMfaGateService mfaGate,
        IOptions<MfaOptions> mfaOptions,
        IReturnUrlValidator returnUrlValidator,
        IOptions<BootstrapOptions> bootstrap)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(ctx);
        }
        catch
        {
            return Results.Redirect(BrandedRegister(ctx, null, "invalid"));
        }

        var form = await ctx.Request.ReadFormAsync();
        if (!ctx.RequestServices.GetRequiredService<IOptions<AuthOptions>>().Value.EnableEmailPasswordLogin)
        {
            var ru = string.IsNullOrWhiteSpace(form["returnUrl"].ToString()) ? "/" : form["returnUrl"].ToString();
            return Results.Redirect(BrandedRegister(ctx, ru, "local_disabled"));
        }

        var displayName = form["displayName"].ToString();
        var email = form["email"].ToString();
        var password = form["password"].ToString();
        var wantDokploy = string.Equals(form["wantDokploy"].ToString(), "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(form["wantDokploy"].ToString(), "on", StringComparison.OrdinalIgnoreCase);
        var returnUrl = string.IsNullOrWhiteSpace(form["returnUrl"].ToString()) ? "/" : form["returnUrl"].ToString();

        if (!returnUrlValidator.IsSafePostLoginReturnUrl(returnUrl, ctx.Request)
            || string.IsNullOrWhiteSpace(displayName) || displayName.Length > 120
            || string.IsNullOrWhiteSpace(email)
            || string.IsNullOrWhiteSpace(password) || password.Length < 8 || password.Length > 100)
            return Results.Redirect(BrandedRegister(ctx, returnUrl, "invalid"));

        if (!await ClientLoginMethodsHttpExtensions.IsLoginMethodAllowedAsync(
                ctx, ClientLoginMethodCatalog.Password.Id, returnUrl, ctx.RequestAborted))
            return Results.Redirect(BrandedRegister(ctx, returnUrl, "provider"));

        var normSignup = EmailNormalizer.Normalize(email);
        if (normSignup is null)
            return Results.Redirect(BrandedRegister(ctx, returnUrl, "invalid"));

        var existing = await localAccounts.FindUserForPasswordLinkByEmailAsync(email, ctx.RequestAborted);
        User user;
        var linkedToExisting = false;

        if (existing is not null)
        {
            if (existing.LocalLogin is not null)
                return Results.Redirect(BrandedRegister(ctx, returnUrl, "email"));

            var linkResult = await localAccounts.SetPasswordAsync(
                existing.Id,
                email,
                password,
                ctx.RequestAborted);
            if (linkResult is SetPasswordResult.EmailNotOwnedByUser or SetPasswordResult.InvalidEmail)
                return Results.Redirect(BrandedRegister(ctx, returnUrl, "invalid"));
            if (linkResult is SetPasswordResult.UserDisabled)
                return Results.Redirect(BrandedRegister(ctx, returnUrl, "disabled"));

            user = await db.Users
                .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
                .FirstAsync(u => u.Id == existing.Id, ctx.RequestAborted);
            linkedToExisting = true;
            await db.Users
                .Where(u => u.Id == user.Id)
                .ExecuteUpdateAsync(
                    s => s.SetProperty(x => x.LastLoginMethod, MercantecAuthClaims.LoginMethodValues.Password),
                    ctx.RequestAborted);
        }
        else
        {
            if (await db.LocalLogins.AnyAsync(
                    l => l.Email.Trim().ToLower() == normSignup,
                    ctx.RequestAborted))
                return Results.Redirect(BrandedRegister(ctx, returnUrl, "email"));

            user = await localAccounts.CreateUserWithPasswordAsync(
                displayName,
                email,
                password,
                LoginBrandingUrls.ClientIdFromContext(ctx),
                ctx.RequestAborted);

            var adminEmail = bootstrap.Value.AdminEmail;
            if (!string.IsNullOrWhiteSpace(adminEmail)
                && string.Equals(email, adminEmail, StringComparison.OrdinalIgnoreCase))
            {
                var adminRole = await db.Roles.FirstAsync(r => r.Name == "Admin", ctx.RequestAborted);
                db.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = adminRole.Id });
                await db.SaveChangesAsync(ctx.RequestAborted);
            }
        }

        if (!linkedToExisting)
        {
            if (wantDokploy)
            {
                try
                {
                    await ctx.RequestServices.GetRequiredService<IDokployProvisionService>()
                        .TryProvisionIfRequestedAsync(
                            user,
                            wantDokploy: true,
                            dokployPassword: password,
                            ctx.RequestAborted);
                }
                catch (Exception ex)
                {
                    ctx.RequestServices.GetRequiredService<ILoggerFactory>()
                        .CreateLogger("AccountSignup")
                        .LogError(ex, "Dokploy-provision kastede uventet for {UserId}", user.Id);
                }
            }

            var accountEmail = ctx.RequestServices.GetRequiredService<IAccountEmailService>();
            try
            {
                await accountEmail.SendEmailConfirmationAsync(
                    user,
                    LoginBrandingUrls.ClientIdFromContext(ctx),
                    ctx.RequestAborted);
            }
            catch (Exception ex)
            {
                ctx.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger("AccountSignup")
                    .LogError(ex, "Kunne ikke sende bekræftelsesmail til {UserId}", user.Id);
            }

            await ctx.RequestServices.GetRequiredService<IAuthUsageTracker>()
                .RecordPasswordSignupAsync(
                    user.Id,
                    LoginBrandingUrls.ClientIdFromContext(ctx),
                    ctx.RequestAborted);

            return Results.Redirect(LoginBrandingUrls.ConfirmEmailSent(
                returnUrl,
                email,
                status: "sent",
                clientId: LoginBrandingUrls.ClientIdFromContext(ctx)));
        }

        var roles = await db.UserRoles
            .Where(ur => ur.UserId == user.Id)
            .Include(ur => ur.Role)
            .Select(ur => ur.Role!.Name)
            .ToListAsync(ctx.RequestAborted);
        var tracker = ctx.RequestServices.GetRequiredService<IAuthUsageTracker>();
        await tracker.RecordPasswordLinkAsync(user.Id, ctx.RequestAborted);

        var mfaUrl = await SignInHelper.EstablishSessionAfterPrimaryAuthAsync(
            ctx,
            user,
            roles,
            MercantecAuthClaims.LoginMethodValues.Password,
            returnUrl,
            mfaGate,
            mfaOptions,
            [MercantecAuthClaims.AmrValues.Password]);
        if (mfaUrl is not null)
            return Results.Redirect(mfaUrl);

        return returnUrl.StartsWith("/", StringComparison.Ordinal)
            ? Results.LocalRedirect(returnUrl)
            : Results.Redirect(returnUrl);
    }

    private static async Task<IResult> HandleSetPasswordAsync(
        HttpContext ctx,
        IAntiforgery antiforgery,
        ILocalAccountService localAccounts)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(ctx);
        }
        catch
        {
            return Results.Redirect("/Account/LinkedAccounts?error=invalid_token");
        }

        if (!ctx.RequestServices.GetRequiredService<IOptions<AuthOptions>>().Value.EnableEmailPasswordLogin)
            return Results.Redirect("/Account/LinkedAccounts?error=local_disabled");

        var form = await ctx.Request.ReadFormAsync();
        var email = form["email"].ToString();
        var password = form["password"].ToString();
        var confirm = form["passwordConfirm"].ToString();
        var returnUrl = string.IsNullOrWhiteSpace(form["returnUrl"].ToString())
            ? "/Account/LinkedAccounts"
            : form["returnUrl"].ToString();

        if (!Guid.TryParse(ctx.User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId))
            return Results.Redirect("/Account/Login");

        if (!string.Equals(password, confirm, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(password)
            || password.Length < 8
            || password.Length > 100
            || string.IsNullOrWhiteSpace(email))
            return RedirectWithQuery(returnUrl, "error=password_invalid");

        var result = await localAccounts.SetPasswordAsync(userId, email, password, ctx.RequestAborted);
        var q = result switch
        {
            SetPasswordResult.Created or SetPasswordResult.Updated => "password_set=1",
            SetPasswordResult.EmailNotOwnedByUser => "error=password_email",
            SetPasswordResult.UserDisabled => "error=disabled",
            _ => "error=password_invalid",
        };

        if (q == "password_set=1")
            await ctx.RequestServices.GetRequiredService<IAuthUsageTracker>()
                .RecordPasswordLinkAsync(userId, ctx.RequestAborted);

        return RedirectWithQuery(returnUrl, q);
    }

    private static async Task<IResult> HandleDokployProvisionAsync(
        HttpContext ctx,
        IAntiforgery antiforgery,
        IDokployProvisionService provision)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(ctx);
        }
        catch
        {
            return Results.Redirect("/Account/LinkedAccounts?error=invalid_token");
        }

        var form = await ctx.Request.ReadFormAsync();
        var returnUrl = string.IsNullOrWhiteSpace(form["returnUrl"].ToString())
            ? "/Account/LinkedAccounts"
            : form["returnUrl"].ToString();
        if (!returnUrl.StartsWith("/Account/", StringComparison.Ordinal))
            returnUrl = "/Account/LinkedAccounts";

        if (!Guid.TryParse(ctx.User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId))
            return Results.Redirect("/Account/Login");

        var password = form["password"].ToString();
        var confirm = form["passwordConfirm"].ToString();
        if (!string.Equals(password, confirm, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(password)
            || password.Length < 8
            || password.Length > 100)
            return RedirectWithQuery(returnUrl, "error=dokploy_password");

        var result = await provision.ProvisionAsync(userId, password, ctx.RequestAborted);
        var q = result.Status switch
        {
            DokployProvisionStatus.AlreadyProvisioned => "dokploy=already",
            DokployProvisionStatus.LinkedExisting => "dokploy=linked",
            DokployProvisionStatus.Created => "dokploy=created",
            DokployProvisionStatus.MissingEmail => "error=dokploy_email",
            DokployProvisionStatus.Disabled => "error=dokploy_disabled",
            DokployProvisionStatus.InvalidPassword => "error=dokploy_password",
            _ => "error=dokploy_failed",
        };

        return RedirectWithQuery(returnUrl, q);
    }

    private static async Task<IResult> HandleDokployResetPasswordAsync(
        HttpContext ctx,
        IAntiforgery antiforgery,
        IDokployProvisionService provision)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(ctx);
        }
        catch
        {
            return Results.Redirect("/Account/LinkedAccounts?error=invalid_token");
        }

        var form = await ctx.Request.ReadFormAsync();
        var returnUrl = string.IsNullOrWhiteSpace(form["returnUrl"].ToString())
            ? "/Account/LinkedAccounts"
            : form["returnUrl"].ToString();
        if (!returnUrl.StartsWith("/Account/", StringComparison.Ordinal))
            returnUrl = "/Account/LinkedAccounts";

        if (!Guid.TryParse(ctx.User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId))
            return Results.Redirect("/Account/Login");

        var password = form["password"].ToString();
        var confirm = form["passwordConfirm"].ToString();
        if (!string.Equals(password, confirm, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(password)
            || password.Length < 8
            || password.Length > 100)
            return RedirectWithQuery(returnUrl, "error=dokploy_password");

        var result = await provision.ResetPasswordAsync(userId, password, ctx.RequestAborted);
        var q = result.Status switch
        {
            DokployProvisionStatus.PasswordReset => "dokploy=password_reset",
            DokployProvisionStatus.MissingEmail => "error=dokploy_email",
            DokployProvisionStatus.Disabled => "error=dokploy_disabled",
            DokployProvisionStatus.InvalidPassword => "error=dokploy_password",
            _ => "error=dokploy_failed",
        };

        return RedirectWithQuery(returnUrl, q);
    }

    private static string BrandedLogin(HttpContext ctx, string? returnUrl, string? error) =>
        LoginBrandingUrls.Login(returnUrl, error, LoginBrandingUrls.ClientIdFromContext(ctx));

    private static IResult RetryPasswordLogin(HttpContext ctx, string returnUrl, string email, bool rememberEmail)
    {
        var clientId = LoginBrandingUrls.ClientIdFromReturnUrlOrCookie(returnUrl, ctx);
        if (email.Length <= 254 && clientId.Length <= 200 && System.Net.Mail.MailAddress.TryCreate(email, out var address))
        {
            var temp = ctx.RequestServices.GetRequiredService<ITempDataDictionaryFactory>().GetTempData(ctx);
            temp[LoginModel.RetryEmailKey] = address.Address;
            temp[LoginModel.RetryClientKey] = clientId;
            temp[LoginModel.RetryRememberEmailKey] = rememberEmail;
            temp.Save();
        }
        return Results.Redirect(BrandedLogin(ctx, returnUrl, "invalid"));
    }

    private static string BrandedRegister(HttpContext ctx, string? returnUrl, string? error) =>
        LoginBrandingUrls.Register(returnUrl, error, LoginBrandingUrls.ClientIdFromContext(ctx));
}
