using Azure.Storage.Blobs;
using Ecare.Infrastructure.Storage;
using Microsoft.Extensions.Options;

namespace Ecare.Application.Tests;

public class ProductImageUrlResolverTests
{
    private const string AccountHost = "sagrpdss001wlvmiebfjakfc.blob.core.windows.net";

    private static ProductImageUrlResolver Make(string publicBaseUrl)
        => new(ProductImageBlobClient.Create(new ProductImagesOptions(), new BlobServiceClient(new Uri("https://" + AccountHost))),
               Options.Create(new ProductImagesOptions { PublicBaseUrl = publicBaseUrl }));

    [Fact]
    public void Resolve_uses_the_configured_public_base_url_regardless_of_any_request()
    {
        var resolver = Make("https://kiosk-api.example/");

        var url = resolver.Resolve($"https://{AccountHost}/ecare-ciment-images/5_Procima.png");

        Assert.Equal("https://kiosk-api.example/catalog/images/5_Procima.png", url);
    }

    [Fact]
    public void Resolve_leaves_foreign_urls_unchanged()
    {
        var resolver = Make("https://kiosk-api.example");

        var legacy = "https://mycimarfluxblob.blob.core.windows.net/ecare-images/5_Procima.png";

        Assert.Equal(legacy, resolver.Resolve(legacy));
        Assert.Null(resolver.Resolve(null));
    }

    [Fact]
    public void Resolve_is_idempotent_on_an_already_resolved_url()
    {
        var resolver = Make("https://kiosk-api.example");
        var once = resolver.Resolve($"https://{AccountHost}/ecare-ciment-images/5_Procima.png");

        Assert.Equal(once, resolver.Resolve(once));
    }
}
