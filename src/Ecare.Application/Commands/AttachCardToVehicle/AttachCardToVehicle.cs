using MediatR;

namespace Ecare.Application.Commands.AttachCardToVehicle;

/// <summary>Card + chauffeur attached to an existing vehicle (POST /api/vehicules/{id}/carte).</summary>
public sealed class AttachCardToVehicleDto
{
    public string? CarteSLV { get; set; }
    public string? RfidHex { get; set; }
    public string? ChauffeurName { get; set; }
    public string? PermisConducteur { get; set; }
    public int? PlombsNumber { get; set; }
}

public sealed record AttachCardToVehicleCommand(int VehicleId, AttachCardToVehicleDto Card) : IRequest<AttachCardToVehicleResult>;

public enum AttachCardToVehicleOutcome
{
    Attached,
    VehicleNotFound,
    Invalid,
    CardAlreadyUsed,
}

public sealed record AttachCardToVehicleResult(AttachCardToVehicleOutcome Outcome, IReadOnlyList<string> Errors)
{
    public static AttachCardToVehicleResult Ok() => new(AttachCardToVehicleOutcome.Attached, Array.Empty<string>());
    public static AttachCardToVehicleResult Fail(AttachCardToVehicleOutcome outcome, params string[] errors) => new(outcome, errors);
}

/// <summary>The vehicle row as read before attaching a card.</summary>
public sealed class VehicleCardState
{
    public int Id { get; set; }
    public string? CarteSLV { get; set; }
    public int IsClient { get; set; }
    public int IsTransporteur { get; set; }
    public string? TruckType { get; set; }
    public string? CodeTruckSap { get; set; }
    public string? Status { get; set; }
}

public static class AttachCardRules
{
    private const string Citerne = "citerne";

    public static IReadOnlyList<string> Validate(VehicleCardState vehicle, AttachCardToVehicleDto card)
    {
        var errors = new List<string>();
        if (!string.IsNullOrWhiteSpace(vehicle.CarteSLV))
            errors.Add($"Ce vehicule a deja une carte ({vehicle.CarteSLV.Trim()}).");
        if (string.Equals(vehicle.Status?.Trim(), "INACTIVE", StringComparison.OrdinalIgnoreCase))
            errors.Add("Ce vehicule est inactif.");
        if (vehicle.IsClient != 1 && vehicle.IsTransporteur != 1)
            errors.Add("Le vehicule n'a pas de type Client ou Transporteur : modifiez-le dans la liste des vehicules.");
        if (string.IsNullOrWhiteSpace(vehicle.TruckType) || string.IsNullOrWhiteSpace(vehicle.CodeTruckSap))
            errors.Add("Type camion et code camion SAP manquants sur le vehicule : completez-le dans la liste des vehicules.");
        if (string.IsNullOrWhiteSpace(card.CarteSLV)) errors.Add("Carte SLV obligatoire.");
        if (string.IsNullOrWhiteSpace(card.RfidHex)) errors.Add("RFID obligatoire.");
        if (string.IsNullOrWhiteSpace(card.ChauffeurName)) errors.Add("Nom du chauffeur obligatoire.");
        if (string.IsNullOrWhiteSpace(card.PermisConducteur)) errors.Add("Permis du chauffeur obligatoire.");
        if (IsCiterne(vehicle) && (card.PlombsNumber ?? 0) <= 0)
            errors.Add("Nombre de plombs obligatoire pour une citerne.");
        return errors;
    }

    public static int PlombsToStore(VehicleCardState vehicle, AttachCardToVehicleDto card) =>
        IsCiterne(vehicle) ? card.PlombsNumber ?? 0 : 0;

    private static bool IsCiterne(VehicleCardState vehicle) =>
        string.Equals(vehicle.TruckType?.Trim(), Citerne, StringComparison.OrdinalIgnoreCase);
}
