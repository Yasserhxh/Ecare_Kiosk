using System.ComponentModel.DataAnnotations;

namespace Ecare.Infrastructure.Storage;

/// <summary>
/// Section <c>ProductImages</c>. The public base URL of this API is required because product
/// image URLs are also built outside HTTP requests (SignalR inbound scans), where the current
/// request cannot be used, and a relative path would resolve against the kiosk front's origin.
/// </summary>
public sealed class ProductImagesOptions
{
    public const string SectionName = "ProductImages";

    [Required(AllowEmptyStrings = false)]
    [Url]
    public string PublicBaseUrl { get; set; } = default!;
}
