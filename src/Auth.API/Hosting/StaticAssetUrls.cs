using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Auth.API.Hosting;

public sealed class StaticAssetUrls(IWebHostEnvironment environment)
{
    private readonly ConcurrentDictionary<string, string> _publishedUrls = new(StringComparer.Ordinal);

    public string For(string path) => environment.IsDevelopment()
        ? VersionedPath(path)
        : _publishedUrls.GetOrAdd(path, VersionedPath);

    // Published files are immutable for the lifetime of a container. Reading them once
    // avoids allocating the file watches used by the default MVC version provider.
    private string VersionedPath(string path)
    {
        var file = environment.WebRootFileProvider.GetFileInfo(path.TrimStart('/'));
        if (!file.Exists) return path;
        using var stream = file.CreateReadStream();
        var hash = Convert.ToHexStringLower(SHA256.HashData(stream));
        return $"{path}?v={hash[..16]}";
    }
}
