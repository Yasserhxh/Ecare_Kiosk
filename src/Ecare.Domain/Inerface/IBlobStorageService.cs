
using Ecare.Domain.ValueObjects;
using Microsoft.AspNetCore.Http;

public interface IBlobStorageService
{
    Task<BlobUploadResult> UploadAsync(IFormFile file, CancellationToken ct = default);
    Task<IReadOnlyList<BlobUploadResult>> UploadManyAsync(IFormFileCollection files, CancellationToken ct = default);

    Task<string> GetReadSasUrlAsync(string blobName, CancellationToken ct = default);

    /// <summary>
    /// Opens a product image from the private product-images container for the display proxy.
    /// Null when the blob does not exist. The name must already be validated by the caller.
    /// </summary>
    Task<ProductImageContent?> OpenProductImageAsync(string blobName, CancellationToken ct = default);
}
