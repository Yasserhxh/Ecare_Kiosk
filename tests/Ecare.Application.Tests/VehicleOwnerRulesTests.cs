using Ecare.Application.Vehicles;
using Xunit;

namespace Ecare.Application.Tests;

public class VehicleOwnerRulesTests
{
    [Fact]
    public void Validate_Client_WithCodeAndName_ReturnsClientOwner()
    {
        var result = VehicleOwnerRules.Validate(new VehicleOwnerInput("client", " 0001251058 ", " ALZOU ", null, null, null));

        Assert.Empty(result.Errors);
        Assert.NotNull(result.Owner);
        Assert.Equal(VehicleOwnerType.Client, result.Owner!.Type);
        Assert.Equal("0001251058", result.Owner.CodeClientSap);
        Assert.Equal("ALZOU", result.Owner.ClientName);
        Assert.Equal(1, result.Owner.IsClient);
        Assert.Equal(0, result.Owner.IsTransporteur);
    }

    [Fact]
    public void Validate_Transporteur_WithCodeAndName_ReturnsTransporteurOwner()
    {
        var result = VehicleOwnerRules.Validate(new VehicleOwnerInput("Transporteur", null, null, "ZE0001", " ", "TRANS OB"));

        Assert.Empty(result.Errors);
        Assert.Equal(VehicleOwnerType.Transporteur, result.Owner!.Type);
        Assert.Equal("ZE0001", result.Owner.CodeTransporteurSap);
        Assert.Null(result.Owner.CodeTransporteurSapCimar);
        Assert.Equal("TRANS OB", result.Owner.TransporteurName);
        Assert.Equal(0, result.Owner.IsClient);
        Assert.Equal(1, result.Owner.IsTransporteur);
    }

    [Fact]
    public void Validate_TransporteurWithOnlyCimarCode_IsAccepted()
    {
        var result = VehicleOwnerRules.Validate(new VehicleOwnerInput("transporteur", null, null, null, "ZX0001", "TRANS OB"));

        Assert.Empty(result.Errors);
        Assert.Equal("ZX0001", result.Owner!.CodeTransporteurSapCimar);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("chauffeur")]
    public void Validate_MissingOrUnknownType_IsRejected(string? type)
    {
        var result = VehicleOwnerRules.Validate(new VehicleOwnerInput(type, "1", "A", null, null, null));

        Assert.Null(result.Owner);
        Assert.Contains(result.Errors, e => e.Contains("Client ou Transporteur"));
    }

    [Theory]
    [InlineData(null, "ALZOU")]
    [InlineData("0001251058", " ")]
    public void Validate_ClientWithoutCodeOrName_IsRejected(string? code, string? name)
    {
        var result = VehicleOwnerRules.Validate(new VehicleOwnerInput("client", code, name, null, null, null));

        Assert.Null(result.Owner);
        Assert.NotEmpty(result.Errors);
    }

    [Theory]
    [InlineData(null, null, "TRANS OB")]
    [InlineData("ZE0001", null, "")]
    public void Validate_TransporteurWithoutCodeOrName_IsRejected(string? code, string? cimar, string? name)
    {
        var result = VehicleOwnerRules.Validate(new VehicleOwnerInput("transporteur", null, null, code, cimar, name));

        Assert.Null(result.Owner);
        Assert.NotEmpty(result.Errors);
    }
}
