/// <summary>
/// Turns the blob URL stored in <c>EcareCiments.ImageUrl</c> into a URL the kiosk browser can load.
/// Values that are not product-image blobs of our storage account are returned unchanged.
/// </summary>
public interface IProductImageUrlResolver
{
    string? Resolve(string? imageUrl);
}
