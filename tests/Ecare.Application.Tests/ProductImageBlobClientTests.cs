using Azure.Storage.Blobs;
using Ecare.Infrastructure.Storage;

namespace Ecare.Application.Tests;

/// <summary>
/// Les images produits sont dans un autre compte de stockage que les fichiers du kiosque (07/12/2026) :
/// le client images utilise ProductImages:StorageConnectionString quand elle est fournie.
/// </summary>
public class ProductImageBlobClientTests
{
    private static readonly BlobServiceClient KioskFiles = new(new Uri("https://mycimarfluxblob.blob.core.windows.net"));

    [Fact]
    public void Create_AvecChaineImages_UtiliseLeCompteDesImages()
    {
        var options = new ProductImagesOptions
        {
            StorageConnectionString = "DefaultEndpointsProtocol=https;AccountName=imagesaccount;AccountKey=dGVzdA==;EndpointSuffix=core.windows.net"
        };

        var client = ProductImageBlobClient.Create(options, KioskFiles);

        Assert.Equal("imagesaccount.blob.core.windows.net", client.Client.Uri.Host);
    }

    [Fact]
    public void Create_SansChaineImages_UtiliseLeCompteDuKiosque()
    {
        var client = ProductImageBlobClient.Create(new ProductImagesOptions(), KioskFiles);

        Assert.Same(KioskFiles, client.Client);
    }
}
