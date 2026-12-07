using System.Text.RegularExpressions;

namespace Ecare.Infrastructure.Storage;

/// <summary>
/// Rules shared with the MyCimar client portal for cement product images:
/// one private container, plain image file names, MIME type derived from the extension.
/// <c>EcareCiments.ImageUrl</c> holds the full blob URL; each application rewrites it to its
/// own display proxy because the storage account denies all public network access.
/// </summary>
public static class ProductImageStorage
{
    public const string ContainerName = "ecare-ciment-images";
    public const string ProxyRoutePrefix = "/catalog/images/";

    private const int MaxBlobNameLength = 120;

    private static readonly Dictionary<string, string> AllowedExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [".png"] = "image/png",
            [".jpg"] = "image/jpeg",
            [".jpeg"] = "image/jpeg",
            [".webp"] = "image/webp",
        };

    // Single segment: letters, digits, space, '_', '-', '.', no '/', '\' or '%'.
    private static readonly Regex BlobNamePattern =
        new(@"^[A-Za-z0-9][A-Za-z0-9 _\-\.]*\z", RegexOptions.Compiled);

    public static bool IsValidBlobName(string? blobName)
    {
        if (string.IsNullOrWhiteSpace(blobName) || blobName.Length > MaxBlobNameLength)
            return false;

        if (!BlobNamePattern.IsMatch(blobName) || blobName.Contains(".."))
            return false;

        return AllowedExtensions.ContainsKey(Path.GetExtension(blobName));
    }

    public static string GetContentType(string blobName)
    {
        if (AllowedExtensions.TryGetValue(Path.GetExtension(blobName), out var contentType))
            return contentType;

        throw new ArgumentException("Unsupported image extension.");
    }
}

/// <summary>Rate limit of the anonymous product-image proxy (per client IP).</summary>
public static class ProductImageRateLimit
{
    public const string PolicyName = "product-images";
    public const int PermitLimitPerWindow = 300;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
}

/// <summary>Pure URL rewriting used by <see cref="IProductImageUrlResolver"/>.</summary>
public static class ProductImageUrls
{
    /// <summary>
    /// Rewrites a product-image blob URL of <paramref name="accountHost"/> to this API's proxy.
    /// Any other value (foreign host, other container, relative path, null) is returned unchanged.
    /// With a null or empty <paramref name="publicBaseUrl"/> the result is a relative path.
    /// </summary>
    public static string? ToProxyUrl(string? imageUrl, string accountHost, string? publicBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(imageUrl) ||
            !Uri.TryCreate(imageUrl, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Host, accountHost, StringComparison.OrdinalIgnoreCase))
            return imageUrl;

        var segments = uri.AbsolutePath.TrimStart('/').Split('/');
        if (segments.Length != 2 ||
            !string.Equals(segments[0], ProductImageStorage.ContainerName, StringComparison.OrdinalIgnoreCase))
            return imageUrl;

        var blobName = Uri.UnescapeDataString(segments[1]);
        if (!ProductImageStorage.IsValidBlobName(blobName))
            return imageUrl;

        var baseUrl = (publicBaseUrl ?? string.Empty).TrimEnd('/');
        return baseUrl + ProductImageStorage.ProxyRoutePrefix + Uri.EscapeDataString(blobName);
    }
}
