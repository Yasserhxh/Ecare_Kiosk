using Dapper;
using Ecare.Shared;
using MediatR;

namespace Ecare.Application.Commands.AttachCardToVehicle;

/// <summary>
/// Puts a permanent card (SLV + RFID) and its chauffeur on an existing vehicle row of Ecare_ClientEquipements:
/// one row per truck, the client / transporteur fields stay the vehicle's. Same duplicate rules and Ecare_Tags
/// creation as CreateClientEquipementHandler.
/// </summary>
public sealed class AttachCardToVehicleHandler : IRequestHandler<AttachCardToVehicleCommand, AttachCardToVehicleResult>
{
    private readonly IUnitOfWork _uow;

    public AttachCardToVehicleHandler(IUnitOfWork uow) => _uow = uow;

    public async Task<AttachCardToVehicleResult> Handle(AttachCardToVehicleCommand request, CancellationToken ct)
    {
        await _uow.BeginAsync(ct);
        try
        {
            var result = await AttachAsync(request, ct);
            if (result.Outcome == AttachCardToVehicleOutcome.Attached)
                await _uow.CommitAsync(ct);
            else
                await _uow.RollbackAsync(ct);
            return result;
        }
        catch
        {
            await _uow.RollbackAsync(ct);
            throw;
        }
    }

    private async Task<AttachCardToVehicleResult> AttachAsync(AttachCardToVehicleCommand request, CancellationToken ct)
    {
        const string vehicleSql = """
            SELECT Id, CarteSLV, ISNULL(IsClient, 0) AS IsClient, ISNULL(IsTransporteur, 0) AS IsTransporteur, TruckType, CodeTruckSap, Status
            FROM dbo.Ecare_ClientEquipements WITH (UPDLOCK, ROWLOCK)
            WHERE Id = @Id;
            """;

        var vehicle = await _uow.Connection.QuerySingleOrDefaultAsync<VehicleCardState>(
            new CommandDefinition(vehicleSql, new { Id = request.VehicleId }, _uow.Transaction, cancellationToken: ct));
        if (vehicle is null)
            return AttachCardToVehicleResult.Fail(AttachCardToVehicleOutcome.VehicleNotFound, "Vehicule introuvable.");

        var card = request.Card;
        var errors = AttachCardRules.Validate(vehicle, card);
        if (errors.Count > 0)
            return AttachCardToVehicleResult.Fail(AttachCardToVehicleOutcome.Invalid, errors.ToArray());

        var carteSlv = card.CarteSLV!.Trim();
        var rfidHex = card.RfidHex!.Trim();

        const string duplicateSql = """
            SELECT TOP(1) Id
            FROM dbo.Ecare_ClientEquipements
            WHERE Id <> @Id
              AND (ISNULL(IsClient, 0) = 1 OR ISNULL(IsTransporteur, 0) = 1)
              AND (LTRIM(RTRIM(CarteSLV)) = @CarteSLV OR LTRIM(RTRIM(RfidHex)) = @RfidHex);
            """;

        var duplicateId = await _uow.Connection.QuerySingleOrDefaultAsync<int?>(
            new CommandDefinition(duplicateSql, new { Id = vehicle.Id, CarteSLV = carteSlv, RfidHex = rfidHex }, _uow.Transaction, cancellationToken: ct));
        if (duplicateId.HasValue)
            return AttachCardToVehicleResult.Fail(AttachCardToVehicleOutcome.CardAlreadyUsed,
                $"La carte SLV {carteSlv} (ou ce RFID) existe deja comme carte permanente.");

        // Provisional tag already in stock: reuse it (provisoire -> permanente), otherwise register it.
        const string ensureTagSql = """
            IF NOT EXISTS (SELECT 1 FROM dbo.Ecare_Tags WHERE LTRIM(RTRIM(CarteSLV)) = @CarteSLV OR LTRIM(RTRIM(RfidHex)) = @RfidHex)
                INSERT INTO dbo.Ecare_Tags (CarteSLV, RfidHex) VALUES (@CarteSLV, @RfidHex);
            """;
        await _uow.Connection.ExecuteAsync(
            new CommandDefinition(ensureTagSql, new { CarteSLV = carteSlv, RfidHex = rfidHex }, _uow.Transaction, cancellationToken: ct));

        const string attachSql = """
            UPDATE dbo.Ecare_ClientEquipements
            SET CarteSLV = @CarteSLV,
                RfidHex = @RfidHex,
                ChauffeurName = @ChauffeurName,
                PermisConducteur = @PermisConducteur,
                PlombsNumber = @PlombsNumber
            WHERE Id = @Id;
            """;
        await _uow.Connection.ExecuteAsync(new CommandDefinition(attachSql, new
        {
            Id = vehicle.Id,
            CarteSLV = carteSlv,
            RfidHex = rfidHex,
            ChauffeurName = card.ChauffeurName!.Trim(),
            PermisConducteur = card.PermisConducteur!.Trim(),
            PlombsNumber = AttachCardRules.PlombsToStore(vehicle, card),
        }, _uow.Transaction, cancellationToken: ct));

        return AttachCardToVehicleResult.Ok();
    }
}
