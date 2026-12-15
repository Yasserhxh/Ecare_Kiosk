using Ecare.Application.Commands.AttachCardToVehicle;
using Xunit;

namespace Ecare.Application.Tests;

public class AttachCardRulesTests
{
    private static AttachCardToVehicleDto Card(string? slv = "4598", string? hex = "8E51CD9A", string? chauffeur = "SAID ENAANI",
        string? permis = "AB123", int? plombs = null) =>
        new() { CarteSLV = slv, RfidHex = hex, ChauffeurName = chauffeur, PermisConducteur = permis, PlombsNumber = plombs };

    private static VehicleCardState Vehicle(string? carte = "", int isClient = 1, int isTransporteur = 0, string? truckType = "Plateau",
        string? codeTruckSap = "ZT0001") =>
        new() { Id = 7, CarteSLV = carte, IsClient = isClient, IsTransporteur = isTransporteur, TruckType = truckType, CodeTruckSap = codeTruckSap };

    [Theory]
    [InlineData(null, "ZT0001")]
    [InlineData("Plateau", " ")]
    public void Validate_VehicleWithoutTruckTypeOrCode_IsRejected(string? truckType, string? codeTruckSap) =>
        Assert.Contains(AttachCardRules.Validate(Vehicle(truckType: truckType, codeTruckSap: codeTruckSap), Card()), e => e.Contains("liste des vehicules"));

    [Fact]
    public void Validate_FreeTypedVehicleAndCompleteCard_HasNoErrors() =>
        Assert.Empty(AttachCardRules.Validate(Vehicle(), Card()));

    [Theory]
    [InlineData(null, "8E51CD9A", "X", "P")]
    [InlineData("4598", " ", "X", "P")]
    [InlineData("4598", "8E51CD9A", "", "P")]
    [InlineData("4598", "8E51CD9A", "X", null)]
    public void Validate_MissingCardOrDriverField_IsRejected(string? slv, string? hex, string? chauffeur, string? permis) =>
        Assert.NotEmpty(AttachCardRules.Validate(Vehicle(), Card(slv, hex, chauffeur, permis)));

    [Fact]
    public void Validate_VehicleAlreadyCarryingACard_IsRejected() =>
        Assert.Contains(AttachCardRules.Validate(Vehicle(carte: "1234"), Card()), e => e.Contains("deja une carte"));

    [Fact]
    public void Validate_VehicleWithoutType_IsRejected() =>
        Assert.Contains(AttachCardRules.Validate(Vehicle(isClient: 0, isTransporteur: 0), Card()), e => e.Contains("Client ou Transporteur"));

    [Fact]
    public void Validate_InactiveVehicle_IsRejected()
    {
        var vehicle = Vehicle();
        vehicle.Status = "INACTIVE";
        Assert.Contains(AttachCardRules.Validate(vehicle, Card()), e => e.Contains("inactif"));
    }

    [Fact]
    public void Validate_CiterneWithoutPlombs_IsRejected() =>
        Assert.Contains(AttachCardRules.Validate(Vehicle(truckType: "Citerne"), Card(plombs: 0)), e => e.Contains("plombs"));

    [Fact]
    public void Validate_CiterneWithPlombs_IsAccepted() =>
        Assert.Empty(AttachCardRules.Validate(Vehicle(truckType: "citerne"), Card(plombs: 4)));

    [Fact]
    public void PlombsToStore_NonCiterne_IsZero() =>
        Assert.Equal(0, AttachCardRules.PlombsToStore(Vehicle(truckType: "Plateau"), Card(plombs: 5)));
}
