using System.ComponentModel.DataAnnotations;

namespace Ecare.Infrastructure.Storage;

/// <summary>
/// Section <c>ProductImages</c>. The public base URL of this API defaults to the prod kiosk address (overridable by configuration) because product
/// image URLs are also built outside HTTP requests (SignalR inbound scans), where the current
/// request cannot be used, and a relative path would resolve against the kiosk front's origin.
/// </summary>
public sealed class ProductImagesOptions
{
    public const string SectionName = "ProductImages";

    /// <summary>Adresse publique de l'API kiosque en prod, utilisée sans paramètre App Service (07/12/2026).</summary>
    public const string DefaultPublicBaseUrl = "https://app-emea-we-dhubprod-digitalhub-mgmt-001.azurewebsites.net";

    [Required(AllowEmptyStrings = false)]
    [Url]
    public string PublicBaseUrl { get; set; } = DefaultPublicBaseUrl;

    /// <summary>
    /// Compte de stockage des images (secret) : fourni par appsettings.Secrets.json (hors git) ou par
    /// la configuration App Service. Absent : le compte BlobStorage du kiosque est utilisé.
    /// </summary>
    public string? StorageConnectionString { get; set; }
}
