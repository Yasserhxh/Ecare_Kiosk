using Ecare.Infrastructure.Storage;

namespace Ecare.Application.Tests;

public class ProductImageUrlsTests
{
    private const string AccountHost = "sagrpdss001wlvmiebfjakfc.blob.core.windows.net";
    private const string ApiBase = "https://app-emea-we-dhubprod-digitalhub-mgmt-001.azurewebsites.net";

    [Fact]
    public void ContainerName_is_the_shared_private_product_images_container()
    {
        Assert.Equal("ecare-ciment-images", ProductImageStorage.ContainerName);
    }

    [Theory]
    [InlineData("5_Procima.png")]
    [InlineData("5_Procima.PNG")]
    [InlineData("1_Cimartob_SAC PAL.png")]
    [InlineData("a0b1c2d3-e4f5-4a6b-8c7d-9e0f1a2b3c4d.jpg")]
    [InlineData("x.webp")]
    public void IsValidBlobName_accepts_plain_image_file_names(string name)
    {
        Assert.True(ProductImageStorage.IsValidBlobName(name));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("../5_Procima.png")]
    [InlineData("sub/5_Procima.png")]
    [InlineData("sub\\5_Procima.png")]
    [InlineData("5_Procima.exe")]
    [InlineData("5_Procima")]
    [InlineData("5_Pro%cima.png")]
    [InlineData("5_Procima.png\n")]
    public void IsValidBlobName_rejects_paths_and_non_images(string? name)
    {
        Assert.False(ProductImageStorage.IsValidBlobName(name));
    }

    [Theory]
    [InlineData("x.PNG", "image/png")]
    [InlineData("x.jpg", "image/jpeg")]
    [InlineData("x.jpeg", "image/jpeg")]
    [InlineData("x.webp", "image/webp")]
    public void GetContentType_is_derived_from_the_extension(string name, string expected)
    {
        Assert.Equal(expected, ProductImageStorage.GetContentType(name));
    }

    [Fact]
    public void ToProxyUrl_rewrites_a_product_image_blob_url_to_the_api_proxy()
    {
        var url = ProductImageUrls.ToProxyUrl(
            $"https://{AccountHost}/ecare-ciment-images/1_Cimartob_SAC%20PAL.png", AccountHost, ApiBase);

        Assert.Equal(ApiBase + "/catalog/images/1_Cimartob_SAC%20PAL.png", url);
    }

    [Fact]
    public void ToProxyUrl_trims_a_trailing_slash_on_the_base_url()
    {
        var url = ProductImageUrls.ToProxyUrl(
            $"https://{AccountHost}/ecare-ciment-images/5_Procima.png", AccountHost, ApiBase + "/");

        Assert.Equal(ApiBase + "/catalog/images/5_Procima.png", url);
    }

    [Theory]
    [InlineData("https://mycimarfluxblob.blob.core.windows.net/ecare-images/5_Procima.png")]
    [InlineData("https://sagrpdss001wlvmiebfjakfc.blob.core.windows.net/ecare-files/cheque.png")]
    [InlineData("https://sagrpdss001wlvmiebfjakfc.blob.core.windows.net/ecare-ciment-images/sub/x.png")]
    [InlineData("/media/CPJ55-SAC-PALLETTES.png")]
    [InlineData("")]
    [InlineData(null)]
    public void ToProxyUrl_leaves_other_urls_unchanged(string? url)
    {
        Assert.Equal(url, ProductImageUrls.ToProxyUrl(url, AccountHost, ApiBase));
    }

    [Fact]
    public void ToProxyUrl_without_base_url_returns_a_relative_proxy_path()
    {
        var url = ProductImageUrls.ToProxyUrl(
            $"https://{AccountHost}/ecare-ciment-images/5_Procima.png", AccountHost, null);

        Assert.Equal("/catalog/images/5_Procima.png", url);
    }
}
