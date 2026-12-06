using Auth.API.Data;
using Auth.API.Models;
using Auth.API.Models.Entities;
using Auth.API.Options;
using Microsoft.Extensions.Options;

namespace Auth.API.Services;

public sealed class AccountEmailService(
    AuthDbContext db,
    IEmailService emailService,
    IUserActionTokenService tokenService,
    EmailTemplateRenderer templates,
    IOptions<EmailOptions> emailOptions) : IAccountEmailService
{
    private readonly EmailOptions _options = emailOptions.Value;

    public Task SendEmailConfirmationAsync(User user, string? clientId = null, CancellationToken cancellationToken = default) =>
        SendActionEmailAsync(
            user,
            clientId,
            "confirm-email.html",
            "Bekræft din e-mail",
            "Bekræft din e-mail for at aktivere din konto.",
            "/account/confirm-email",
            UserActionTokenPurpose.EmailConfirmation,
            TimeSpan.FromHours(_options.EmailConfirmExpiryHours),
            $"{_options.EmailConfirmExpiryHours} {(_options.EmailConfirmExpiryHours == 1 ? "time" : "timer")}",
            cancellationToken);

    public Task SendPasswordResetAsync(User user, string? clientId = null, CancellationToken cancellationToken = default) =>
        SendActionEmailAsync(
            user,
            clientId,
            "reset-password.html",
            "Nulstil din adgangskode",
            "Følg linket for at vælge en ny adgangskode.",
            "/Account/ResetPassword",
            UserActionTokenPurpose.PasswordReset,
            TimeSpan.FromMinutes(_options.PasswordResetExpiryMinutes),
            $"{_options.PasswordResetExpiryMinutes} {(_options.PasswordResetExpiryMinutes == 1 ? "minut" : "minutter")}",
            cancellationToken);

    public async Task SendPasswordChangedNoticeAsync(User user, string? clientId = null, CancellationToken cancellationToken = default) =>
        await SendSecurityNoticeAsync(
            user,
            clientId,
            "Din adgangskode er ændret",
            "Din adgangskode er blevet ændret.",
            "Adgangskode opdateret",
            $"din adgangskode til {{brandTitle}} er blevet ændret.",
            cancellationToken: cancellationToken);

    public Task SendTotpEnabledNoticeAsync(User user, string? clientId = null, CancellationToken cancellationToken = default) =>
        SendSecurityNoticeAsync(
            user,
            clientId,
            "To-faktor aktiveret",
            "Authenticator-app (TOTP) er aktiveret på din konto.",
            "To-faktor aktiveret",
            "to-faktor-godkendelse via authenticator-app er nu aktiveret på din konto.",
            cancellationToken: cancellationToken);

    public Task SendTotpDisabledNoticeAsync(User user, string? clientId = null, CancellationToken cancellationToken = default) =>
        SendSecurityNoticeAsync(
            user,
            clientId,
            "To-faktor deaktiveret",
            "Authenticator-app (TOTP) er deaktiveret på din konto.",
            "To-faktor deaktiveret",
            "to-faktor-godkendelse via authenticator-app er blevet deaktiveret på din konto.",
            cancellationToken: cancellationToken);

    public Task SendPasskeyAddedNoticeAsync(
        User user,
        string passkeyName,
        string? clientId = null,
        CancellationToken cancellationToken = default) =>
        SendSecurityNoticeAsync(
            user,
            clientId,
            "Ny passkey tilføjet",
            $"En ny passkey ({passkeyName}) er registreret på din konto.",
            "Passkey tilføjet",
            "en ny passkey er blevet registreret på din konto.",
            DetailParagraph("Passkey", passkeyName),
            cancellationToken);

    public Task SendPasskeyRemovedNoticeAsync(
        User user,
        string passkeyName,
        string? clientId = null,
        CancellationToken cancellationToken = default) =>
        SendSecurityNoticeAsync(
            user,
            clientId,
            "Passkey fjernet",
            $"Passkey «{passkeyName}» er fjernet fra din konto.",
            "Passkey fjernet",
            "en passkey er blevet fjernet fra din konto.",
            DetailParagraph("Passkey", passkeyName),
            cancellationToken);

    private async Task SendSecurityNoticeAsync(
        User user,
        string? clientId,
        string subjectCore,
        string preheader,
        string eventTitle,
        string eventBody,
        string? eventDetailBlock = null,
        CancellationToken cancellationToken = default)
    {
        var palette = await EmailThemeCatalog.ResolveForClientAsync(db, emailOptions, clientId, cancellationToken);
        var body = eventBody.Replace("{brandTitle}", palette.BrandTitle, StringComparison.Ordinal);
        var values = new Dictionary<string, string>
        {
            ["displayName"] = user.DisplayName,
            ["eventTitle"] = eventTitle,
            ["eventBody"] = body,
            ["eventDetailBlock"] = eventDetailBlock ?? string.Empty,
            ["supportUrl"] = _options.PublicBaseUrl.TrimEnd('/'),
            ["preheader"] = preheader,
        };
        var html = await templates.RenderThemedAsync("security-notice.html", palette, values);
        await emailService.SendAsync(new EmailMessage
        {
            ToAddress = RequireEmail(user),
            ToName = user.DisplayName,
            Subject = $"{subjectCore} — {palette.BrandTitle}",
            HtmlBody = html,
        }, cancellationToken);
    }

    private static string DetailParagraph(string label, string value) =>
        $"""<p class="email-detail" style="margin:0 0 16px;font-size:14px;line-height:1.55;"><strong>{label}:</strong> {System.Net.WebUtility.HtmlEncode(value)}</p>""";

    private async Task SendActionEmailAsync(
        User user,
        string? clientId,
        string templateFile,
        string subjectCore,
        string preheader,
        string actionPath,
        UserActionTokenPurpose purpose,
        TimeSpan lifetime,
        string expiresIn,
        CancellationToken cancellationToken)
    {
        var token = await tokenService.IssueAsync(user.Id, purpose, lifetime, cancellationToken);
        var palette = await EmailThemeCatalog.ResolveForClientAsync(db, emailOptions, clientId, cancellationToken);
        var actionUrl = $"{_options.PublicBaseUrl.TrimEnd('/')}{actionPath}?token={Uri.EscapeDataString(token)}";
        var values = new Dictionary<string, string>
        {
            ["displayName"] = user.DisplayName,
            ["actionUrl"] = actionUrl,
            ["expiresIn"] = expiresIn,
            ["preheader"] = preheader,
        };
        var html = await templates.RenderThemedAsync(templateFile, palette, values);

        await emailService.SendAsync(new EmailMessage
        {
            ToAddress = RequireEmail(user),
            ToName = user.DisplayName,
            Subject = $"{subjectCore} — {palette.BrandTitle}",
            HtmlBody = html,
            TextBody = $"""
                Hej {user.DisplayName}

                {preheader}
                {actionUrl}

                Linket udløber om {expiresIn}.
                Hvis du ikke selv har bedt om denne e-mail, kan du ignorere den.

                {palette.BrandTitle}
                """,
        }, cancellationToken);
    }

    private static string RequireEmail(User user) =>
        string.IsNullOrWhiteSpace(user.Email)
            ? throw new InvalidOperationException($"Bruger {user.Id} har ingen e-mail.")
            : user.Email;
}
