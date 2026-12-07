using System.ComponentModel.DataAnnotations;
using Ecare.Infrastructure.Storage;

namespace Ecare.Application.Tests;

/// <summary>
/// Sans paramètre App Service, l'API doit démarrer (ValidateOnStart) avec l'adresse publique du kiosque (07/12/2026).
/// </summary>
public class ProductImagesOptionsTests
{
    [Fact]
    public void PublicBaseUrl_SansConfiguration_EstLAdresseDuKiosqueEtValide()
    {
        var options = new ProductImagesOptions();

        Assert.Equal("https://app-emea-we-dhubprod-digitalhub-mgmt-001.azurewebsites.net", options.PublicBaseUrl);
        Assert.True(Validator.TryValidateObject(options, new ValidationContext(options), null, validateAllProperties: true));
    }
}
