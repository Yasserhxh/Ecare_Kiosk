using Azure.Storage.Blobs;
using Microsoft.Extensions.Options;

namespace Ecare.Infrastructure.Storage;

/// <summary>
/// Resolves product-image blob URLs to this API's <c>/catalog/images/{name}</c> proxy using the
/// configured public base URL (<see cref="ProductImagesOptions.PublicBaseUrl"/>), never the
/// incoming request, so the result is identical for HTTP and SignalR-driven handlers.
/// </summary>
public sealed class ProductImageUrlResolver : IProductImageUrlResolver
{
    private readonly string _accountHost;
    private readonly string _publicBaseUrl;

    public ProductImageUrlResolver(BlobServiceClient blobServiceClient, IOptions<ProductImagesOptions> options)
    {
        _accountHost = blobServiceClient.Uri.Host;
        _publicBaseUrl = options.Value.PublicBaseUrl;
    }

    public string? Resolve(string? imageUrl)
        => ProductImageUrls.ToProxyUrl(imageUrl, _accountHost, _publicBaseUrl);
}
