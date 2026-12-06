using System.Net;
using System.Text.RegularExpressions;

namespace Auth.API.Services;

public sealed class EmailTemplateRenderer(IWebHostEnvironment env)
{
    private readonly string _templateDir = Path.Combine(env.WebRootPath, "email-templates");
    private static readonly Regex Placeholder = new(@"\{\{([a-zA-Z][a-zA-Z0-9]*)\}\}");

    public async Task<string> RenderThemedAsync(
        string bodyTemplateFileName,
        EmailThemePalette palette,
        IReadOnlyDictionary<string, string> values)
    {
        var merged = new Dictionary<string, string>(palette.ToTemplateValues(), StringComparer.Ordinal);
        foreach (var (key, value) in values)
            merged[key] = value;

        var body = await RenderAsync(bodyTemplateFileName, merged);
        merged["content"] = body;
        return await RenderAsync("layout.html", merged);
    }

    private async Task<string> RenderAsync(string templateFileName, IReadOnlyDictionary<string, string> values)
    {
        var path = Path.Combine(_templateDir, templateFileName);
        if (!File.Exists(path))
            throw new FileNotFoundException($"E-mail-skabelon mangler: {templateFileName}", path);

        var html = await File.ReadAllTextAsync(path);
        return Placeholder.Replace(html, match =>
        {
            var key = match.Groups[1].Value;
            if (!values.TryGetValue(key, out var value))
                throw new InvalidOperationException($"Ukendt felt i {templateFileName}: {key}");

            // These fragments are composed server-side from already escaped values.
            return key is "logoBlock" or "content" or "eventDetailBlock"
                ? value
                : WebUtility.HtmlEncode(value);
        });
    }
}
