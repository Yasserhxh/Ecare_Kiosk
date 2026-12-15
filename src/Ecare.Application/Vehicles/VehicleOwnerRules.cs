namespace Ecare.Application.Vehicles;

public enum VehicleOwnerType
{
    Client,
    Transporteur,
}

/// <summary>Owner fields as sent by the "Ajouter / modifier un vehicule" form.</summary>
public sealed record VehicleOwnerInput(
    string? OwnerType,
    string? CodeClientSap,
    string? ClientName,
    string? CodeTransporteurSap,
    string? CodeTransporteurSapCimar,
    string? TransporteurName);

/// <summary>Validated owner of a vehicle; only the fields of its own type are set.</summary>
public sealed record VehicleOwner(
    VehicleOwnerType Type,
    string? CodeClientSap,
    string? ClientName,
    string? CodeTransporteurSap,
    string? CodeTransporteurSapCimar,
    string? TransporteurName)
{
    public int IsClient => Type == VehicleOwnerType.Client ? 1 : 0;
    public int IsTransporteur => Type == VehicleOwnerType.Transporteur ? 1 : 0;
}

public sealed record VehicleOwnerValidation(VehicleOwner? Owner, IReadOnlyList<string> Errors);

/// <summary>
/// A vehicle (row of Ecare_ClientEquipements) belongs to a client or to a transporteur. The permanent card form then
/// takes these owner fields from the vehicle instead of letting the agent type them.
/// </summary>
public static class VehicleOwnerRules
{
    public const string ClientValue = "client";
    public const string TransporteurValue = "transporteur";

    public static VehicleOwnerValidation Validate(VehicleOwnerInput input)
    {
        var errors = new List<string>();
        var type = ParseType(input.OwnerType);
        if (type is null)
        {
            errors.Add("Le type du vehicule doit etre Client ou Transporteur.");
            return new VehicleOwnerValidation(null, errors);
        }

        if (type == VehicleOwnerType.Client)
        {
            var code = Clean(input.CodeClientSap);
            var name = Clean(input.ClientName);
            if (code is null) errors.Add("Code client SAP obligatoire pour un vehicule client.");
            if (name is null) errors.Add("Nom du client obligatoire pour un vehicule client.");
            return errors.Count > 0
                ? new VehicleOwnerValidation(null, errors)
                : new VehicleOwnerValidation(new VehicleOwner(VehicleOwnerType.Client, code, name, null, null, null), errors);
        }

        var codeSap = Clean(input.CodeTransporteurSap);
        var codeCimar = Clean(input.CodeTransporteurSapCimar);
        var transporteurName = Clean(input.TransporteurName);
        if (codeSap is null && codeCimar is null) errors.Add("Code transporteur SAP (ou SAP CIMAR) obligatoire pour un vehicule transporteur.");
        if (transporteurName is null) errors.Add("Nom du transporteur obligatoire pour un vehicule transporteur.");
        return errors.Count > 0
            ? new VehicleOwnerValidation(null, errors)
            : new VehicleOwnerValidation(new VehicleOwner(VehicleOwnerType.Transporteur, null, null, codeSap, codeCimar, transporteurName), errors);
    }

    public static VehicleOwnerType? ParseType(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        ClientValue => VehicleOwnerType.Client,
        TransporteurValue => VehicleOwnerType.Transporteur,
        _ => null,
    };

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
