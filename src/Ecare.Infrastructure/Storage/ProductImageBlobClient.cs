using Azure.Storage.Blobs;

namespace Ecare.Infrastructure.Storage;

/// <summary>
/// Client du compte de stockage des images produits (conteneur ecare-ciment-images), distinct du
/// compte des fichiers du kiosque : ProductImages:StorageConnectionString quand elle est fournie,
/// sinon le client BlobStorage du kiosque (07/12/2026).
/// </summary>
public sealed class ProductImageBlobClient
{
    private ProductImageBlobClient(BlobServiceClient client) => Client = client;

    public BlobServiceClient Client { get; }

    public static ProductImageBlobClient Create(ProductImagesOptions options, BlobServiceClient kioskFiles)
        => string.IsNullOrWhiteSpace(options.StorageConnectionString)
            ? new ProductImageBlobClient(kioskFiles)
            : new ProductImageBlobClient(new BlobServiceClient(options.StorageConnectionString));
}
