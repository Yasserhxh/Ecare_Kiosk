using Ecare.Domain.ValueObjects;
using Ecare.Infrastructure.Storage;
using Azure;
using Dapper;
using Ecare.Api.Logging;
using Ecare.Application.Commands;
using Ecare.Application.Commands.AttachCardToVehicle;
using Ecare.Application.Commands.CreateClientEquipement;
using Ecare.Application.Vehicles;
using Ecare.Application.Commands.NewCard.NewClientEquipment;
//using Ecare.Application.Commands.Logs;
using Ecare.Application.Commands.UpdateCommercialAnnulation;
using Ecare.Application.Queries;
using Ecare.Application.Queries.GetLegendById;
using Ecare.Application.Queries.Legend;
using Ecare.Application.Services;
using Ecare.Application.Services.Handlers;
using Ecare.Shared;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.SignalR.Management;
using Microsoft.Net.Http.Headers;
using System.Data;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Ecare.Api.Endpoints;

public static class OtherEndpoints
{
    public static IEndpointRouteBuilder MapOtherEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/line/start", async (StartLoadingCommand c, IMediator m) =>
            await m.Send(c));

        app.MapGet("/catalog/items", async (IMediator m, CancellationToken ct) =>
            await m.Send(new GetCimentsQuery(), ct));

        // Display proxy for product images: the storage account denies all public network
        // access (403 even with a valid SAS), so the kiosk <img> tags point here and the API
        // streams the blob. Anonymous like /catalog/items (an <img> cannot send a bearer token);
        // restricted to the product-images container and validated image names only.
        app.MapGet("/catalog/images/{blobName}", async (
            string blobName,
            IBlobStorageService storage,
            HttpResponse response,
            ILoggerFactory loggerFactory,
            CancellationToken ct) =>
        {
            if (!ProductImageStorage.IsValidBlobName(blobName))
                return Results.NotFound();

            ProductImageContent? image;
            try
            {
                image = await storage.OpenProductImageAsync(blobName, ct);
            }
            catch (RequestFailedException ex)
            {
                // Storage-side failure (firewall, timeout, auth): logged once here, surfaced as a
                // bad gateway so the kiosk shows a broken image instead of a 500.
                loggerFactory.CreateLogger("Catalog.Images")
                    .LogError(ex, "Blob storage error while reading product image {BlobName} (status {Status}).", blobName, ex.Status);
                return Results.StatusCode(StatusCodes.Status502BadGateway);
            }

            if (image is null)
                return Results.NotFound();

            response.Headers.CacheControl = "public, max-age=86400";
            response.Headers.XContentTypeOptions = "nosniff";
            var entityTag = string.IsNullOrEmpty(image.ETag) ? null : new EntityTagHeaderValue(image.ETag);
            return Results.Stream(image.Stream, image.ContentType, lastModified: image.LastModified, entityTag: entityTag);
        })
        .RequireRateLimiting(ProductImageRateLimit.PolicyName)
        .WithName("GetProductImage")
        .WithTags("Catalog");

        // SignalR negotiate endpoint
        app.MapGet("/signalr/negotiate", async (
            string hub,
            string? deviceId,
            ServiceManager manager,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(hub))
                return Results.BadRequest("hub is required");

            await using var hubContext = await manager.CreateHubContextAsync(hub, ct);

            var negotiation = await hubContext.NegotiateAsync(new NegotiationOptions
            {
                UserId = string.IsNullOrWhiteSpace(deviceId) ? null : deviceId,
                TokenLifetime = TimeSpan.FromHours(1)
            }, ct);

            return Results.Ok(new
            {
                url = negotiation.Url,
                accessToken = negotiation.AccessToken,
                deviceId
            });
        });

        app.MapPost("/api/client-equipements",
            async (CreateClientEquipementDto dto, IMediator mediator) =>
            {
                if (string.IsNullOrWhiteSpace(dto.Matricule))
                    return Results.BadRequest(new { error = "Matricule is required" });

                if (string.IsNullOrWhiteSpace(dto.CarteSLV))
                    return Results.BadRequest(new { error = "CarteSLV is required" });

                try
                {
                    var id = await mediator.Send(new CreateClientEquipementCommand(dto));

                    return Results.Ok(new
                    {
                        Id = id,
                        Message = "Client equipement created successfully."
                    });
                }
                catch (InvalidOperationException ex)
                {
                    return Results.Conflict(new { message = ex.Message });
                }
            })
            .RequireAuthorization("Perm:Rfid.Write");

        app.MapGet("/api/client-equipements", async (
            int? isClient,
            int? isTransporteur,
            int? isDriver,
            string? status,
            string? carteSlv,
            IDbConnectionFactory factory,
            CancellationToken ct) =>
        {
            using var conn = factory.Create();
            if (conn.State != ConnectionState.Open)
                await ((dynamic)conn).OpenAsync(ct);

            var where = new StringBuilder(" WHERE 1=1 ");
            var param = new DynamicParameters();

            if (isClient.HasValue)
            {
                where.Append(" AND ISNULL(IsClient, 0) = @IsClient ");
                param.Add("@IsClient", isClient.Value);
            }

            if (isTransporteur.HasValue)
            {
                where.Append(" AND ISNULL(IsTransporteur, 0) = @IsTransporteur ");
                param.Add("@IsTransporteur", isTransporteur.Value);
            }

            if (isDriver.HasValue)
            {
                where.Append(" AND ISNULL(IsDriver, 0) = @IsDriver ");
                param.Add("@IsDriver", isDriver.Value);
            }

            if (!string.IsNullOrWhiteSpace(status))
            {
                where.Append(" AND ISNULL(Status, '') = @Status ");
                param.Add("@Status", status.Trim());
            }

            if (!string.IsNullOrWhiteSpace(carteSlv))
            {
                where.Append($" AND {NormalizeSql("CarteSLV")} = @CarteSlv ");
                param.Add("@CarteSlv", NormalizeCardNumber(carteSlv));
            }

            var sql = $@"
SELECT
    Id,
    ClientName,
    CarteSLV,
    Matricule,
    ChauffeurName,
    RfidHex,
    CodeClientSAP,
    Status,
    Type,
    PlombsNumber,
    PTAC,
    TARE,
    IsClient,
    IsTransporteur,
    IsDriver,
    TransporteurName,
    CodeTransporteurSap,
    CodeTruckSap,
    CodeTransporteurSapCimar,
    TruckType,
    PermisConducteur
FROM dbo.Ecare_ClientEquipements
{where}
ORDER BY Id DESC;";

            var data = await conn.QueryAsync(sql, param);
            return Results.Ok(data);
        })
        .RequireAuthorization("Perm:Rfid.Read");

        app.MapGet("/api/vehicules", async (
            int page,
            int pageSize,
            string? matricule,
            string? ownerType,
            bool? withoutCard,
            IDbConnectionFactory factory,
            CancellationToken ct) =>
        {
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 500);

            using var conn = factory.Create();
            if (conn.State != ConnectionState.Open)
                await ((dynamic)conn).OpenAsync(ct);

            var where = new StringBuilder("""
                WHERE NULLIF(LTRIM(RTRIM(ISNULL(Matricule, ''))), '') IS NOT NULL
                """);
            var param = new DynamicParameters();

            // Filtres de la carte permanente : vehicules d'un type, sans carte, actifs.
            switch (VehicleOwnerRules.ParseType(ownerType))
            {
                case VehicleOwnerType.Client:
                    where.Append(" AND ISNULL(IsClient, 0) = 1 ");
                    break;
                case VehicleOwnerType.Transporteur:
                    where.Append(" AND ISNULL(IsTransporteur, 0) = 1 ");
                    break;
            }

            if (withoutCard == true)
                where.Append(" AND NULLIF(LTRIM(RTRIM(ISNULL(CarteSLV, ''))), '') IS NULL AND ISNULL(Status, '') <> 'INACTIVE' ");

            if (!string.IsNullOrWhiteSpace(matricule))
            {
                where.Append(" AND Matricule LIKE @Matricule ");
                param.Add("@Matricule", $"%{matricule.Trim()}%");
            }

            param.Add("@Skip", (page - 1) * pageSize);
            param.Add("@Take", pageSize);

            var countSql = $"SELECT COUNT(*) FROM dbo.Ecare_ClientEquipements {where};";
            var dataSql = $"""
                SELECT
                    Id,
                    Matricule,
                    PTAC,
                    TARE,
                    TruckType,
                    CodeTruckSap,
                    Status,
                    ClientName,
                    TransporteurName,
                    ChauffeurName,
                    CarteSLV,
                    CodeClientSAP,
                    CodeTransporteurSap,
                    CodeTransporteurSapCimar,
                    IsClient,
                    IsTransporteur,
                    IsDriver,
                    CASE
                        WHEN ISNULL(IsClient, 0) = 1 AND ISNULL(IsTransporteur, 0) = 1 THEN 'Client / transporteur'
                        WHEN ISNULL(IsClient, 0) = 1 THEN 'Client'
                        WHEN ISNULL(IsTransporteur, 0) = 1 THEN 'Transporteur'
                        WHEN ISNULL(IsDriver, 0) = 1 THEN 'Chauffeur'
                        ELSE 'Vehicule libre'
                    END AS AffectationType
                FROM dbo.Ecare_ClientEquipements
                {where}
                ORDER BY Id DESC
                OFFSET @Skip ROWS FETCH NEXT @Take ROWS ONLY;
                """;

            var totalCount = await conn.ExecuteScalarAsync<int>(
                new CommandDefinition(countSql, param, cancellationToken: ct));
            var items = await conn.QueryAsync(
                new CommandDefinition(dataSql, param, cancellationToken: ct));

            return Results.Ok(new { items, totalCount });
        })
        .RequireAuthorization("Perm:LogisticsData.Read");

        app.MapPost("/api/vehicules", async (
            VehicleRequest request,
            IDbConnectionFactory factory,
            CancellationToken ct) =>
        {
            var matricule = NormalizeMatricule(request.Matricule);
            if (string.IsNullOrWhiteSpace(matricule))
                return Results.BadRequest(new { message = "Matricule obligatoire. Format attendu: 1111.A.1." });

            if (request.PTAC <= 0 || request.TARE <= 0)
                return Results.BadRequest(new { message = "PTAC et TARE doivent etre saisis en KG et superieurs a 0." });

            var ownerValidation = VehicleOwnerRules.Validate(request.ToOwnerInput());
            if (ownerValidation.Owner is not { } owner)
                return Results.BadRequest(new { message = string.Join(" ", ownerValidation.Errors) });

            using var conn = factory.Create();
            if (conn.State != ConnectionState.Open)
                await ((dynamic)conn).OpenAsync(ct);

            const string duplicateSql = """
                SELECT TOP (1) Id
                FROM dbo.Ecare_ClientEquipements
                WHERE LTRIM(RTRIM(ISNULL(Matricule, ''))) = @Matricule
                """;

            var duplicateId = await conn.QuerySingleOrDefaultAsync<int?>(
                new CommandDefinition(duplicateSql, new { Matricule = matricule }, cancellationToken: ct));

            if (duplicateId.HasValue)
                return Results.Conflict(new { message = $"Le matricule {matricule} existe deja dans la liste des vehicules." });

            const string insertSql = """
                INSERT INTO dbo.Ecare_ClientEquipements
                (
                    ClientName,
                    CarteSLV,
                    Matricule,
                    ChauffeurName,
                    RfidHex,
                    Status,
                    PTAC,
                    TARE,
                    IsClient,
                    IsTransporteur,
                    IsDriver,
                    TruckType,
                    CodeTruckSap,
                    CodeClientSAP,
                    CodeTransporteurSap,
                    CodeTransporteurSapCimar,
                    TransporteurName
                )
                VALUES
                (
                    ISNULL(@ClientName, ''),
                    '',
                    @Matricule,
                    '',
                    '',
                    COALESCE(NULLIF(@Status, ''), 'ACTIVE'),
                    @PTAC,
                    @TARE,
                    @IsClient,
                    @IsTransporteur,
                    0,
                    @TruckType,
                    @CodeTruckSap,
                    @CodeClientSAP,
                    @CodeTransporteurSap,
                    @CodeTransporteurSapCimar,
                    @TransporteurName
                );

                SELECT CAST(SCOPE_IDENTITY() AS int);
                """;

            var id = await conn.ExecuteScalarAsync<int>(
                new CommandDefinition(insertSql, new
                {
                    Matricule = matricule,
                    request.PTAC,
                    request.TARE,
                    request.TruckType,
                    request.CodeTruckSap,
                    request.Status,
                    owner.IsClient,
                    owner.IsTransporteur,
                    ClientName = owner.ClientName,
                    CodeClientSAP = owner.CodeClientSap,
                    owner.CodeTransporteurSap,
                    owner.CodeTransporteurSapCimar,
                    owner.TransporteurName
                }, cancellationToken: ct));

            return Results.Created($"/api/vehicules/{id}", new { id, matricule });
        })
        .RequireAuthorization("Perm:LogisticsData.Write");

        app.MapPut("/api/vehicules/{id:int}", async (
            int id,
            VehicleRequest request,
            IDbConnectionFactory factory,
            CancellationToken ct) =>
        {
            var matricule = NormalizeMatricule(request.Matricule);
            if (id <= 0)
                return Results.BadRequest(new { message = "Identifiant vehicule invalide." });

            if (string.IsNullOrWhiteSpace(matricule))
                return Results.BadRequest(new { message = "Matricule obligatoire. Format attendu: 1111.A.1." });

            if (request.PTAC <= 0 || request.TARE <= 0)
                return Results.BadRequest(new { message = "PTAC et TARE doivent etre saisis en KG et superieurs a 0." });

            var ownerValidation = VehicleOwnerRules.Validate(request.ToOwnerInput());
            if (ownerValidation.Owner is not { } owner)
                return Results.BadRequest(new { message = string.Join(" ", ownerValidation.Errors) });

            using var conn = factory.Create();
            if (conn.State != ConnectionState.Open)
                await ((dynamic)conn).OpenAsync(ct);

            const string duplicateSql = """
                SELECT TOP (1) Id
                FROM dbo.Ecare_ClientEquipements
                WHERE Id <> @Id
                  AND LTRIM(RTRIM(ISNULL(Matricule, ''))) = @Matricule;
                """;

            var duplicateId = await conn.QuerySingleOrDefaultAsync<int?>(
                new CommandDefinition(duplicateSql, new { Id = id, Matricule = matricule }, cancellationToken: ct));

            if (duplicateId.HasValue)
                return Results.Conflict(new { message = $"Le matricule {matricule} existe deja dans la liste des vehicules." });

            const string updateSql = """
                UPDATE dbo.Ecare_ClientEquipements
                SET
                    Matricule = @Matricule,
                    PTAC = @PTAC,
                    TARE = @TARE,
                    TruckType = @TruckType,
                    CodeTruckSap = @CodeTruckSap,
                    Status = COALESCE(NULLIF(@Status, ''), Status),
                    -- Vehicule sans carte : le type est remplace. Ligne deja carte : on n'enleve jamais un flag existant
                    -- (cartes "Client / transporteur"), on ajoute seulement celui choisi.
                    IsClient = CASE WHEN @IsClient = 1 THEN 1
                                    WHEN NULLIF(LTRIM(RTRIM(ISNULL(CarteSLV, ''))), '') IS NULL THEN 0
                                    ELSE IsClient END,
                    IsTransporteur = CASE WHEN @IsTransporteur = 1 THEN 1
                                          WHEN NULLIF(LTRIM(RTRIM(ISNULL(CarteSLV, ''))), '') IS NULL THEN 0
                                          ELSE IsTransporteur END,
                    ClientName = CASE WHEN @IsClient = 1 THEN @ClientName ELSE ClientName END,
                    CodeClientSAP = CASE WHEN @IsClient = 1 THEN @CodeClientSAP ELSE CodeClientSAP END,
                    CodeTransporteurSap = CASE WHEN @IsTransporteur = 1 THEN @CodeTransporteurSap ELSE CodeTransporteurSap END,
                    CodeTransporteurSapCimar = CASE WHEN @IsTransporteur = 1 THEN @CodeTransporteurSapCimar ELSE CodeTransporteurSapCimar END,
                    TransporteurName = CASE WHEN @IsTransporteur = 1 THEN @TransporteurName ELSE TransporteurName END
                WHERE Id = @Id;
                """;

            var affected = await conn.ExecuteAsync(new CommandDefinition(updateSql, new
            {
                Id = id,
                Matricule = matricule,
                request.PTAC,
                request.TARE,
                request.TruckType,
                request.CodeTruckSap,
                request.Status,
                owner.IsClient,
                owner.IsTransporteur,
                ClientName = owner.ClientName,
                CodeClientSAP = owner.CodeClientSap,
                owner.CodeTransporteurSap,
                owner.CodeTransporteurSapCimar,
                owner.TransporteurName
            }, cancellationToken: ct));

            if (affected == 0)
                return Results.NotFound(new { message = "Vehicule introuvable." });

            return Results.Ok(new { id, matricule, message = "Vehicule mis a jour avec succes." });
        })
        .RequireAuthorization("Perm:LogisticsData.Write");

        // Nouvelle carte permanente : la carte et le chauffeur sont poses sur la ligne du vehicule choisi
        // (client / transporteur et infos camion viennent du vehicule).
        app.MapPost("/api/vehicules/{id:int}/carte", async (
            int id,
            AttachCardToVehicleDto card,
            IMediator mediator,
            CancellationToken ct) =>
        {
            if (id <= 0)
                return Results.BadRequest(new { message = "Identifiant vehicule invalide." });

            var result = await mediator.Send(new AttachCardToVehicleCommand(id, card ?? new AttachCardToVehicleDto()), ct);
            var message = string.Join(" ", result.Errors);
            return result.Outcome switch
            {
                AttachCardToVehicleOutcome.Attached => Results.Ok(new { id, message = "Carte permanente creee sur le vehicule." }),
                AttachCardToVehicleOutcome.VehicleNotFound => Results.NotFound(new { message }),
                AttachCardToVehicleOutcome.CardAlreadyUsed => Results.Conflict(new { message }),
                _ => Results.BadRequest(new { message }),
            };
        })
        .RequireAuthorization("Perm:Rfid.Write");

        app.MapPut("/api/client-equipements/{id:int}", async (
            int id,
            ClientEquipementUpdateRequest request,
            IDbConnectionFactory factory,
            CancellationToken ct) =>
        {
            using var conn = factory.Create();
            if (conn.State != ConnectionState.Open)
                await ((dynamic)conn).OpenAsync(ct);

            const string currentSql = """
                SELECT TOP (1) Id, CarteSLV, RfidHex, Status
                FROM dbo.Ecare_ClientEquipements
                WHERE Id = @Id;
                """;

            var current = await conn.QuerySingleOrDefaultAsync<CardEquipmentRow>(
                new CommandDefinition(currentSql, new { Id = id }, cancellationToken: ct));

            if (current is null)
                return Results.NotFound(new { message = $"Client equipement {id} introuvable." });

            var carteSlv = NormalizeCardNumber(request.CarteSLV ?? current.CarteSLV);
            var rfidHex = request.RfidHex?.Trim() ?? current.RfidHex?.Trim();

            var cardChanged = !string.Equals(
                NormalizeCardNumber(current.CarteSLV),
                carteSlv,
                StringComparison.OrdinalIgnoreCase);

            var hexChanged = !string.Equals(
                current.RfidHex?.Trim() ?? string.Empty,
                rfidHex ?? string.Empty,
                StringComparison.OrdinalIgnoreCase);

            if (cardChanged || hexChanged)
            {
                var duplicateSql = $"""
                    SELECT TOP (1) Id
                    FROM dbo.Ecare_ClientEquipements
                    WHERE Id <> @Id
                      AND (ISNULL(IsClient, 0) = 1 OR ISNULL(IsTransporteur, 0) = 1)
                      AND (
                            (NULLIF(@CarteSLV, '') IS NOT NULL AND {NormalizeSql("CarteSLV")} = @CarteSLV)
                            OR
                            (NULLIF(@RfidHex, '') IS NOT NULL AND LTRIM(RTRIM(ISNULL(RfidHex, ''))) = @RfidHex)
                          );
                    """;

                var duplicateId = await conn.QuerySingleOrDefaultAsync<int?>(
                    new CommandDefinition(
                        duplicateSql,
                        new
                        {
                            Id = id,
                            CarteSLV = carteSlv,
                            RfidHex = rfidHex
                        },
                        cancellationToken: ct));

                if (duplicateId.HasValue)
                    return Results.Conflict(new { message = $"La carte SLV {carteSlv} existe deja comme carte permanente." });
            }

            const string updateSql = """
                UPDATE dbo.Ecare_ClientEquipements
                SET
                    CarteSLV = @CarteSLV,
                    ClientName = @ClientName,
                    Matricule = @Matricule,
                    ChauffeurName = @ChauffeurName,
                    RfidHex = @RfidHex,
                    CodeClientSAP = @CodeClientSAP,
                    Status = @Status,
                    Type = @Type,
                    PlombsNumber = @PlombsNumber,
                    PTAC = @PTAC,
                    TARE = @TARE,
                    IsClient = @IsClient,
                    IsTransporteur = @IsTransporteur,
                    IsDriver = @IsDriver,
                    TransporteurName = @TransporteurName,
                    CodeTransporteurSap = @CodeTransporteurSap,
                    CodeTruckSap = @CodeTruckSap,
                    CodeTransporteurSapCimar = @CodeTransporteurSapCimar,
                    TruckType = @TruckType,
                    PermisConducteur = @PermisConducteur
                WHERE Id = @Id;
                """;

            await conn.ExecuteAsync(new CommandDefinition(updateSql, new
            {
                Id = id,
                CarteSLV = carteSlv,
                request.ClientName,
                request.Matricule,
                request.ChauffeurName,
                RfidHex = rfidHex,
                request.CodeClientSAP,
                request.Status,
                request.Type,
                request.PlombsNumber,
                request.PTAC,
                request.TARE,
                request.IsClient,
                request.IsTransporteur,
                request.IsDriver,
                request.TransporteurName,
                request.CodeTransporteurSap,
                request.CodeTruckSap,
                request.CodeTransporteurSapCimar,
                request.TruckType,
                request.PermisConducteur
            }, cancellationToken: ct));

            if (!string.IsNullOrWhiteSpace(carteSlv) || !string.IsNullOrWhiteSpace(rfidHex))
            {
                var updateTagSql = $"""
                    UPDATE dbo.Ecare_Tags
                    SET
                        CarteSLV = COALESCE(NULLIF(@CarteSLV, ''), CarteSLV),
                        RfidHex = COALESCE(NULLIF(@RfidHex, ''), RfidHex)
                    WHERE ({NormalizeSql("CarteSLV")} = @CurrentCarteSLV)
                       OR (NULLIF(@CurrentRfidHex, '') IS NOT NULL AND LTRIM(RTRIM(ISNULL(RfidHex, ''))) = @CurrentRfidHex);
                    """;

                var updatedTags = await conn.ExecuteAsync(new CommandDefinition(
                    updateTagSql,
                    new
                    {
                        CarteSLV = carteSlv,
                        RfidHex = rfidHex,
                        CurrentCarteSLV = NormalizeCardNumber(current.CarteSLV),
                        CurrentRfidHex = current.RfidHex?.Trim()
                    },
                    cancellationToken: ct));

                if (updatedTags == 0 && !string.IsNullOrWhiteSpace(carteSlv) && !string.IsNullOrWhiteSpace(rfidHex))
                {
                    const string insertTagSql = """
                        INSERT INTO dbo.Ecare_Tags (CarteSLV, RfidHex)
                        VALUES (@CarteSLV, @RfidHex);
                        """;

                    await conn.ExecuteAsync(new CommandDefinition(
                        insertTagSql,
                        new { CarteSLV = carteSlv, RfidHex = rfidHex },
                        cancellationToken: ct));
                }
            }

            return Results.Ok(new { id, message = "Client equipement updated successfully." });
        })
        .RequireAuthorization("Perm:Rfid.Write");

        app.MapGet("/api/ecare-tags", async (
            string? carteSlv,
            string? rfidHex,
            bool? availableOnly,
            IDbConnectionFactory factory,
            CancellationToken ct) =>
        {
            using var conn = factory.Create();
            if (conn.State != ConnectionState.Open)
                await ((dynamic)conn).OpenAsync(ct);

            var where = new StringBuilder(" WHERE 1=1 ");
            var param = new DynamicParameters();

            if (!string.IsNullOrWhiteSpace(carteSlv))
            {
                where.Append($" AND {NormalizeSql("t.CarteSLV")} = @CarteSlv ");
                param.Add("@CarteSlv", NormalizeCardNumber(carteSlv));
            }

            if (!string.IsNullOrWhiteSpace(rfidHex))
            {
                where.Append(" AND RfidHex = @RfidHex ");
                param.Add("@RfidHex", rfidHex.Trim());
            }

            if (availableOnly == true)
            {
                where.Append($"""
                    AND NOT EXISTS (
                        SELECT 1
                        FROM dbo.Ecare_ClientEquipements ce
                        WHERE (ISNULL(ce.IsClient, 0) = 1 OR ISNULL(ce.IsTransporteur, 0) = 1)
                          AND (
                              (NULLIF({NormalizeSql("t.CarteSLV")}, '') IS NOT NULL
                               AND {NormalizeSql("ce.CarteSLV")} = {NormalizeSql("t.CarteSLV")})
                              OR
                              (NULLIF(LTRIM(RTRIM(t.RfidHex)), '') IS NOT NULL
                               AND LTRIM(RTRIM(ISNULL(ce.RfidHex, ''))) = LTRIM(RTRIM(t.RfidHex)))
                          )
                    )
                    AND RIGHT(LTRIM(RTRIM(ISNULL(t.CarteSLV, ''))), 1) <> '*'
                    """);
            }

            var sql = $@"
SELECT
    Id,
    CarteSLV,
    RfidHex
FROM dbo.Ecare_Tags t
{where}
ORDER BY Id DESC;";

            var data = await conn.QueryAsync(sql, param);
            return Results.Ok(data);
        })
        .RequireAuthorization("Perm:Rfid.Read");

        app.MapPost("/api/ecare-tags", async (
            EcareTagRequest request,
            IDbConnectionFactory factory,
            CancellationToken ct) =>
        {
            var carteSlv = request.CarteSLV?.Trim();
            var rfidHex = request.RfidHex?.Trim();
            var normalizedCarte = NormalizeCardNumber(carteSlv);

            if (string.IsNullOrWhiteSpace(carteSlv))
                return Results.BadRequest(new { message = "Le numero de carte est obligatoire." });

            if (string.IsNullOrWhiteSpace(rfidHex))
                return Results.BadRequest(new { message = "Le code HEX de la carte est obligatoire." });

            using var conn = factory.Create();
            if (conn.State != ConnectionState.Open)
                await ((dynamic)conn).OpenAsync(ct);

            const string duplicateSql = """
                SELECT TOP(1) Id
                FROM dbo.Ecare_Tags
                WHERE CASE
                         WHEN RIGHT(LTRIM(RTRIM(CarteSLV)), 1) = '*'
                            THEN LEFT(LTRIM(RTRIM(CarteSLV)), LEN(LTRIM(RTRIM(CarteSLV))) - 1)
                         ELSE LTRIM(RTRIM(CarteSLV))
                      END = @CarteSLV
                   OR LTRIM(RTRIM(RfidHex)) = @RfidHex;
                """;

            var existingId = await conn.QuerySingleOrDefaultAsync<int?>(
                new CommandDefinition(duplicateSql, new { CarteSLV = normalizedCarte, RfidHex = rfidHex }, cancellationToken: ct));

            if (existingId.HasValue)
                return Results.Conflict(new { message = $"La carte SLV {carteSlv} ou son code HEX existe deja." });

            const string insertSql = """
                INSERT INTO dbo.Ecare_Tags (CarteSLV, RfidHex)
                VALUES (@CarteSLV, @RfidHex);

                SELECT CAST(SCOPE_IDENTITY() AS int);
                """;

            var id = await conn.QuerySingleAsync<int>(
                new CommandDefinition(insertSql, new { CarteSLV = carteSlv, RfidHex = rfidHex }, cancellationToken: ct));

            return Results.Created($"/api/ecare-tags/{id}", new
            {
                Id = id,
                CarteSLV = carteSlv,
                RfidHex = rfidHex,
                Message = "Carte provisoire creee avec succes."
            });
        })
        .RequireAuthorization("Perm:Rfid.Write");

        app.MapGet("/api/cards/all", async (
            string? cardNumber,
            string? rfidHex,
            string? cardType,
            bool? includeDisabled,
            IDbConnectionFactory factory,
            CancellationToken ct) =>
        {
            using var conn = factory.Create();
            if (conn.State != ConnectionState.Open)
                await ((dynamic)conn).OpenAsync(ct);

            var where = new StringBuilder(" WHERE 1=1 ");
            var param = new DynamicParameters();

            if (!string.IsNullOrWhiteSpace(cardNumber))
            {
                where.Append(" AND t.RawCardNumber LIKE @CardNumber ");
                param.Add("@CardNumber", $"%{NormalizeCardNumber(cardNumber)}%");
            }

            if (!string.IsNullOrWhiteSpace(rfidHex))
            {
                where.Append(" AND ISNULL(t.RfidHex, '') LIKE @RfidHex ");
                param.Add("@RfidHex", $"%{rfidHex.Trim()}%");
            }

            if (!string.IsNullOrWhiteSpace(cardType))
            {
                where.Append(" AND t.CardType = @CardType ");
                param.Add("@CardType", cardType.Trim().ToLowerInvariant());
            }

            if (includeDisabled != true)
            {
                where.Append(" AND ISNULL(t.IsDisabled, 0) = 0 ");
            }

            var sql = $@"
WITH TagsBase AS
(
    SELECT
        t.Id,
        t.CarteSLV,
        t.RfidHex,
        RawCardNumber = {NormalizeSql("t.CarteSLV")},
        IsDisabled = CASE WHEN RIGHT(LTRIM(RTRIM(ISNULL(t.CarteSLV, ''))), 1) = '*' THEN 1 ELSE 0 END
    FROM dbo.Ecare_Tags t
),
TagsWithEquipment AS
(
    SELECT
        t.Id AS TagId,
        t.CarteSLV AS CardNumber,
        t.RawCardNumber,
        t.RfidHex,
        t.IsDisabled,
        ce.Id AS ClientEquipementId,
        ce.ClientName,
        ce.Matricule,
        ce.ChauffeurName,
        ce.CodeClientSAP,
        ce.Status,
        ce.Type,
        ce.PlombsNumber,
        ce.PTAC,
        ce.TARE,
        ce.IsClient,
        ce.IsTransporteur,
        ce.TransporteurName,
        ce.CodeTransporteurSap,
        ce.CodeTruckSap,
        ce.CodeTransporteurSapCimar,
        ce.TruckType,
        ce.PermisConducteur,
        CardType = CASE
            WHEN ce.Id IS NOT NULL AND (ISNULL(ce.IsClient, 0) = 1 OR ISNULL(ce.IsTransporteur, 0) = 1)
                THEN 'permanente'
            ELSE 'provisoire'
        END
    FROM TagsBase t
    OUTER APPLY
    (
        SELECT TOP (1) ce.*
        FROM dbo.Ecare_ClientEquipements ce
        WHERE (
                NULLIF(t.RawCardNumber, '') IS NOT NULL
                AND {NormalizeSql("ce.CarteSLV")} = t.RawCardNumber
              )
           OR (
                NULLIF(LTRIM(RTRIM(t.RfidHex)), '') IS NOT NULL
                AND LTRIM(RTRIM(ISNULL(ce.RfidHex, ''))) = LTRIM(RTRIM(t.RfidHex))
              )
        ORDER BY ce.Id DESC
    ) ce
)
SELECT
    TagId,
    ClientEquipementId,
    CardNumber,
    RawCardNumber,
    RfidHex,
    CardType,
    IsDisabled,
    Status = CASE
        WHEN IsDisabled = 1 OR UPPER(ISNULL(Status, '')) = 'INACTIVE' THEN 'INACTIVE'
        ELSE 'ACTIVE'
    END,
    ClientName,
    Matricule,
    ChauffeurName,
    CodeClientSAP,
    TransporteurName,
    CodeTransporteurSap,
    CodeTruckSap,
    CodeTransporteurSapCimar,
    TruckType,
    PTAC,
    TARE,
    PlombsNumber,
    PermisConducteur
FROM TagsWithEquipment t
{where}
ORDER BY t.RawCardNumber ASC, t.TagId DESC;";

            var data = await conn.QueryAsync(sql, param);
            return Results.Ok(data);
        })
        .RequireAuthorization("Perm:Rfid.Read");

        app.MapPost("/api/cards/{cardId:int}/disable", async (
            int cardId,
            IDbConnectionFactory factory,
            CancellationToken ct) =>
        {
            using var conn = factory.Create();
            if (conn.State != ConnectionState.Open)
                await ((dynamic)conn).OpenAsync(ct);

            const string selectSql = """
                SELECT TOP (1) Id, CarteSLV, RfidHex
                FROM dbo.Ecare_Tags
                WHERE Id = @Id;
                """;

            var tag = await conn.QuerySingleOrDefaultAsync<CardTagRow>(
                new CommandDefinition(selectSql, new { Id = cardId }, cancellationToken: ct));

            if (tag is null)
                return Results.NotFound(new { message = "Carte introuvable." });

            var rawCard = NormalizeCardNumber(tag.CarteSLV);
            if (string.IsNullOrWhiteSpace(rawCard))
                return Results.BadRequest(new { message = "Le numero de carte est invalide." });

            var disabledCard = AppendDisabledSuffix(rawCard);

            await using var tx = await ((dynamic)conn).BeginTransactionAsync(ct);
            try
            {
                const string disableTagSql = """
                    UPDATE dbo.Ecare_Tags
                    SET CarteSLV = @DisabledCard
                    WHERE Id = @Id;
                    """;

                await conn.ExecuteAsync(new CommandDefinition(
                    disableTagSql,
                    new { Id = tag.Id, DisabledCard = disabledCard },
                    transaction: tx,
                    cancellationToken: ct));

                var disableEquipmentSql = $"""
                    UPDATE dbo.Ecare_ClientEquipements
                    SET
                        CarteSLV = @DisabledCard,
                        Status = 'INACTIVE'
                    WHERE {NormalizeSql("CarteSLV")} = @RawCard
                       OR (NULLIF(LTRIM(RTRIM(@RfidHex)), '') IS NOT NULL AND LTRIM(RTRIM(ISNULL(RfidHex, ''))) = LTRIM(RTRIM(@RfidHex)));
                    """;

                await conn.ExecuteAsync(new CommandDefinition(
                    disableEquipmentSql,
                    new { DisabledCard = disabledCard, RawCard = rawCard, tag.RfidHex },
                    transaction: tx,
                    cancellationToken: ct));

                await tx.CommitAsync(ct);
                return Results.Ok(new
                {
                    tag.Id,
                    CardNumber = disabledCard,
                    Message = "Carte desactivee avec succes."
                });
            }
            catch
            {
                await tx.RollbackAsync(ct);
                throw;
            }
        })
        .RequireAuthorization("Perm:Rfid.Write");

        app.MapPost("/api/cards/{cardId:int}/reactivate", async (
            int cardId,
            IDbConnectionFactory factory,
            CancellationToken ct) =>
        {
            using var conn = factory.Create();
            if (conn.State != ConnectionState.Open)
                await ((dynamic)conn).OpenAsync(ct);

            const string selectSql = """
                SELECT TOP (1) Id, CarteSLV, RfidHex
                FROM dbo.Ecare_Tags
                WHERE Id = @Id;
                """;

            var tag = await conn.QuerySingleOrDefaultAsync<CardTagRow>(
                new CommandDefinition(selectSql, new { Id = cardId }, cancellationToken: ct));

            if (tag is null)
                return Results.NotFound(new { message = "Carte introuvable." });

            var rawCard = NormalizeCardNumber(tag.CarteSLV);
            if (string.IsNullOrWhiteSpace(rawCard))
                return Results.BadRequest(new { message = "Le numero de carte est invalide." });

            var duplicateActiveTagSql = $"""
                SELECT TOP (1) Id
                FROM dbo.Ecare_Tags
                WHERE Id <> @Id
                  AND {NormalizeSql("CarteSLV")} = @RawCard
                  AND RIGHT(LTRIM(RTRIM(ISNULL(CarteSLV, ''))), 1) <> '*';
                """;

            var duplicateActiveTagId = await conn.QuerySingleOrDefaultAsync<int?>(
                new CommandDefinition(
                    duplicateActiveTagSql,
                    new { Id = cardId, RawCard = rawCard },
                    cancellationToken: ct));

            if (duplicateActiveTagId.HasValue)
                return Results.Conflict(new { message = $"Une carte active {rawCard} existe deja." });

            await using var tx = await ((dynamic)conn).BeginTransactionAsync(ct);
            try
            {
                const string reactivateTagSql = """
                    UPDATE dbo.Ecare_Tags
                    SET CarteSLV = @RawCard
                    WHERE Id = @Id;
                    """;

                await conn.ExecuteAsync(new CommandDefinition(
                    reactivateTagSql,
                    new { Id = tag.Id, RawCard = rawCard },
                    transaction: tx,
                    cancellationToken: ct));

                var reactivateEquipmentSql = $"""
                    UPDATE dbo.Ecare_ClientEquipements
                    SET
                        CarteSLV = @RawCard,
                        Status = 'ACTIVE'
                    WHERE {NormalizeSql("CarteSLV")} = @RawCard
                       OR (NULLIF(LTRIM(RTRIM(@RfidHex)), '') IS NOT NULL AND LTRIM(RTRIM(ISNULL(RfidHex, ''))) = LTRIM(RTRIM(@RfidHex)));
                    """;

                await conn.ExecuteAsync(new CommandDefinition(
                    reactivateEquipmentSql,
                    new { RawCard = rawCard, tag.RfidHex },
                    transaction: tx,
                    cancellationToken: ct));

                await tx.CommitAsync(ct);
                return Results.Ok(new
                {
                    tag.Id,
                    CardNumber = rawCard,
                    Message = "Carte reactivee avec succes."
                });
            }
            catch
            {
                await tx.RollbackAsync(ct);
                throw;
            }
        })
        .RequireAuthorization("Perm:Rfid.Write");

        app.MapPost("/api/cards/{cardId:int}/assign", async (
            int cardId,
            CardAssignRequest request,
            IDbConnectionFactory factory,
            CancellationToken ct) =>
        {
            using var conn = factory.Create();
            if (conn.State != ConnectionState.Open)
                await ((dynamic)conn).OpenAsync(ct);

            var currentTag = await conn.QuerySingleOrDefaultAsync<CardTagRow>(
                new CommandDefinition(
                    "SELECT TOP (1) Id, CarteSLV, RfidHex FROM dbo.Ecare_Tags WHERE Id = @Id;",
                    new { Id = cardId },
                    cancellationToken: ct));

            if (currentTag is null)
                return Results.NotFound(new { message = "Carte source introuvable." });

            if (request.ClientEquipementId <= 0 || request.NewTagId <= 0)
                return Results.BadRequest(new { message = "Parametres d'affectation invalides." });

            var equipement = await conn.QuerySingleOrDefaultAsync<CardEquipmentRow>(
                new CommandDefinition(
                    "SELECT TOP (1) Id, CarteSLV, RfidHex, Status FROM dbo.Ecare_ClientEquipements WHERE Id = @Id;",
                    new { Id = request.ClientEquipementId },
                    cancellationToken: ct));

            if (equipement is null)
                return Results.NotFound(new { message = "Equipement introuvable." });

            var newTag = await conn.QuerySingleOrDefaultAsync<CardTagRow>(
                new CommandDefinition(
                    "SELECT TOP (1) Id, CarteSLV, RfidHex FROM dbo.Ecare_Tags WHERE Id = @Id;",
                    new { Id = request.NewTagId },
                    cancellationToken: ct));

            if (newTag is null)
                return Results.NotFound(new { message = "Nouvelle carte introuvable." });

            var oldRawCard = NormalizeCardNumber(equipement.CarteSLV ?? currentTag.CarteSLV);
            var newRawCard = NormalizeCardNumber(newTag.CarteSLV);

            if (string.IsNullOrWhiteSpace(newRawCard))
                return Results.BadRequest(new { message = "La nouvelle carte est invalide." });

            var duplicateSql = $"""
                SELECT TOP (1) ce.Id
                FROM dbo.Ecare_ClientEquipements ce
                WHERE ce.Id <> @ClientEquipementId
                  AND (
                        {NormalizeSql("ce.CarteSLV")} = @NewRawCard
                        OR (NULLIF(LTRIM(RTRIM(@NewRfidHex)), '') IS NOT NULL AND LTRIM(RTRIM(ISNULL(ce.RfidHex, ''))) = LTRIM(RTRIM(@NewRfidHex)))
                      );
                """;

            var duplicateEquipmentId = await conn.QuerySingleOrDefaultAsync<int?>(
                new CommandDefinition(
                    duplicateSql,
                    new
                    {
                        request.ClientEquipementId,
                        NewRawCard = newRawCard,
                        NewRfidHex = newTag.RfidHex
                    },
                    cancellationToken: ct));

            if (duplicateEquipmentId.HasValue)
                return Results.Conflict(new { message = "La nouvelle carte est deja rattachee a un autre equipement." });

            await using var tx = await ((dynamic)conn).BeginTransactionAsync(ct);
            try
            {
                if (request.ReplacePermanentCard && !string.IsNullOrWhiteSpace(oldRawCard))
                {
                    var disabledCard = AppendDisabledSuffix(oldRawCard);

                    var disableOldTagSql = $"""
                        UPDATE dbo.Ecare_Tags
                        SET CarteSLV = @DisabledCard
                        WHERE {NormalizeSql("CarteSLV")} = @OldRawCard
                           OR (NULLIF(LTRIM(RTRIM(@OldRfidHex)), '') IS NOT NULL AND LTRIM(RTRIM(ISNULL(RfidHex, ''))) = LTRIM(RTRIM(@OldRfidHex)));
                        """;

                    await conn.ExecuteAsync(new CommandDefinition(
                        disableOldTagSql,
                        new { DisabledCard = disabledCard, OldRawCard = oldRawCard, OldRfidHex = equipement.RfidHex ?? currentTag.RfidHex },
                        transaction: tx,
                        cancellationToken: ct));
                }

                const string updateEquipmentSql = """
                    UPDATE dbo.Ecare_ClientEquipements
                    SET
                        CarteSLV = @NewCard,
                        RfidHex = @NewRfidHex,
                        Status = 'ACTIVE'
                    WHERE Id = @ClientEquipementId;
                    """;

                await conn.ExecuteAsync(new CommandDefinition(
                    updateEquipmentSql,
                    new
                    {
                        request.ClientEquipementId,
                        NewCard = newRawCard,
                        NewRfidHex = newTag.RfidHex
                    },
                    transaction: tx,
                    cancellationToken: ct));

                if (request.ReplacePermanentCard && !string.IsNullOrWhiteSpace(oldRawCard))
                {
                    const string activeLegendIdsSql = """
                        SELECT Id, OrderId, CommercialOrderId
                        FROM dbo.Ecare_Order_Legend
                        WHERE RFIDCard = @OldRawCard
                          AND ISNULL(BonDeLivraison, '') = ''
                          AND ISNULL(Step, 0) < 5;
                        """;

                    var activeLegends = (await conn.QueryAsync<ActiveLegendReference>(
                        new CommandDefinition(
                            activeLegendIdsSql,
                            new { OldRawCard = oldRawCard },
                            transaction: tx,
                            cancellationToken: ct))).ToList();

                    if (activeLegends.Count > 0)
                    {
                        const string updateLegendSql = """
                            UPDATE dbo.Ecare_Order_Legend
                            SET RFIDCard = @NewCard
                            WHERE RFIDCard = @OldRawCard
                              AND ISNULL(BonDeLivraison, '') = ''
                              AND ISNULL(Step, 0) < 5;
                            """;

                        await conn.ExecuteAsync(new CommandDefinition(
                            updateLegendSql,
                            new { NewCard = newRawCard, OldRawCard = oldRawCard },
                            transaction: tx,
                            cancellationToken: ct));

                        var orderIds = activeLegends.Where(x => x.OrderId.HasValue).Select(x => x.OrderId!.Value).Distinct().ToArray();
                        var commercialOrderIds = activeLegends.Where(x => x.CommercialOrderId.HasValue).Select(x => x.CommercialOrderId!.Value).Distinct().ToArray();

                        if (orderIds.Length > 0)
                        {
                            const string updateOrdersSql = """
                                UPDATE dbo.Orders
                                SET CarteSLV = @NewCard
                                WHERE Id IN @OrderIds;
                                """;

                            await conn.ExecuteAsync(new CommandDefinition(
                                updateOrdersSql,
                                new { NewCard = newRawCard, OrderIds = orderIds },
                                transaction: tx,
                                cancellationToken: ct));
                        }

                        if (commercialOrderIds.Length > 0)
                        {
                            const string updateCommercialOrdersSql = """
                                UPDATE dbo.Ecare_CommercialOrders
                                SET
                                    CarteSLV = @NewCard,
                                    RfidHex = @NewRfidHex
                                WHERE Id IN @CommercialOrderIds;
                                """;

                            await conn.ExecuteAsync(new CommandDefinition(
                                updateCommercialOrdersSql,
                                new
                                {
                                    NewCard = newRawCard,
                                    NewRfidHex = newTag.RfidHex,
                                    CommercialOrderIds = commercialOrderIds
                                },
                                transaction: tx,
                                cancellationToken: ct));
                        }
                    }
                }

                await tx.CommitAsync(ct);
                return Results.Ok(new
                {
                    ClientEquipementId = request.ClientEquipementId,
                    OldCardNumber = oldRawCard,
                    NewCardNumber = newRawCard,
                    NewTagId = newTag.Id,
                    request.ReplacePermanentCard,
                    Message = request.ReplacePermanentCard
                        ? "Carte permanente remplacee avec succes."
                        : "Carte affectee avec succes."
                });
            }
            catch
            {
                await tx.RollbackAsync(ct);
                throw;
            }
        })
        .RequireAuthorization("Perm:Rfid.Write");


        /*app.MapGet("/api/app-logs",
        async ([AsParameters] AppLogsQueryParams q, IMediator med, CancellationToken ct) =>
        {
            var res = await med.Send(new GetAppLogsPagedQuery(
                PageNumber: q.PageNumber ?? 1,
                PageSize: q.PageSize ?? 50,
                Event: q.Event,
                Stage: q.Stage,
                StatusCode: q.StatusCode,
                IsSuccess: q.IsSuccess,
                TraceId: q.TraceId,
                Slv: q.Slv,
                Matricule: q.Matricule,
                FromUtc: q.FromUtc,
                ToUtc: q.ToUtc,
                Search: q.Search,
                IncludeBodies: q.IncludeBodies ?? false
            ), ct);

                return Results.Ok(res);
        });*/

        app.MapGet("/api/legend-documents", async (
            [AsParameters] LegendQueryParams q,
            IMediator mediator,
            IAppLogWriter appLog,
            HttpContext http,
            CancellationToken ct) =>
        {
            var filters = new Dictionary<string, object>();

            if (!string.IsNullOrWhiteSpace(q.Matricule))
                filters["Matricule"] = q.Matricule;

            if (!string.IsNullOrWhiteSpace(q.RFIDCard))
                filters["RFIDCard"] = q.RFIDCard;

            if (!string.IsNullOrWhiteSpace(q.Chantier))
                filters["Chantier"] = q.Chantier;

            if (!string.IsNullOrWhiteSpace(q.Produit1))
                filters["Produit1"] = q.Produit1;

            if (!string.IsNullOrWhiteSpace(q.TypeProduit))
                filters["TypeProduit"] = q.TypeProduit;

            if (q.Step.HasValue)
                filters["Step"] = q.Step.Value;

            var query = new GetLegendBusinessQuery
            {
                DateFrom = q.DateFrom,
                DateTo = q.DateTo,
                HourFrom = q.HourFrom,
                HourTo = q.HourTo,
                MaxStep = q.MaxStep,
                DeliveryStatus = q.DeliveryStatus,
                HasCreditOverrun = q.HasCreditOverrun,
                Filters = filters.Count > 0 ? filters : null
            };

            // Page « Documents » : une erreur serveur est écrite dans dbo.Ecare_AppLogs (filtres, durée,
            // exception) puis relancée — la réponse reste la même erreur 500 qu'avant (06/12/2026).
            var chrono = Stopwatch.StartNew();
            try
            {
                var result = await mediator.Send(query, ct);
                return Results.Ok(result);
            }
            catch (Exception ex) when (AppErrorLog.ShouldLog(ex, ct))
            {
                await appLog.WriteErrorAsync(
                    AppErrorLog.ForRequest("LegendDocuments", "LEGEND_DOCUMENTS_FAILED", http, chrono.ElapsedMilliseconds, ex),
                    CancellationToken.None);
                throw;
            }
        })
        .WithName("GetLegend")
        .WithTags("Legend")
        .WithSummary("Get legend data with filters")
        .WithDescription("""
        Default behavior:
        - Date = today
        - Step < 5

        Supports:
        - Date range
        - Hour range
        - Matricule / Chantier / Produit / Step filters
        - Business mapping (Net, TypeCommande, CFR/EXW)
        """)
        .RequireAuthorization("Perm:Reports.Read");

        app.MapPut("/api/legend-documents/{id:int}/rfid-card", async (
            int id,
            UpdateLegendDocumentCardRequest request,
            IDbConnectionFactory factory,
            CancellationToken ct) =>
        {
            if (id <= 0)
                return Results.BadRequest(new { message = "Identifiant document invalide." });

            using var conn = factory.Create();
            if (conn.State != ConnectionState.Open)
                await ((dynamic)conn).OpenAsync(ct);

            string? newCard = request.RFIDCard?.Trim();
            string? newHex = request.RfidHex?.Trim();

            if (request.TagId.HasValue)
            {
                const string tagSql = """
                    SELECT TOP(1)
                        CarteSLV,
                        RfidHex
                    FROM dbo.Ecare_Tags
                    WHERE Id = @TagId;
                    """;

                var tag = await conn.QuerySingleOrDefaultAsync<dynamic>(
                    new CommandDefinition(tagSql, new { request.TagId }, cancellationToken: ct));

                if (tag is null)
                    return Results.NotFound(new { message = "Carte introuvable dans Ecare_Tags." });

                newCard = Convert.ToString(tag.CarteSLV)?.Trim();
                newHex = Convert.ToString(tag.RfidHex)?.Trim();
            }

            if (string.IsNullOrWhiteSpace(newCard))
                newCard = null;

            var newMatricule = request.Matricule?.Trim();
            var newChauffeurName = request.ChauffeurName?.Trim();
            var newPermisDeConduite = request.PermisDeConduite?.Trim();
            var newTransporteurName = request.TransporteurName?.Trim();
            var newCodeTransporteurSap = request.CodeTransporteurSap?.Trim();

            if (string.IsNullOrWhiteSpace(newCard) &&
                string.IsNullOrWhiteSpace(newMatricule) &&
                string.IsNullOrWhiteSpace(newChauffeurName) &&
                string.IsNullOrWhiteSpace(newPermisDeConduite) &&
                string.IsNullOrWhiteSpace(newTransporteurName) &&
                string.IsNullOrWhiteSpace(newCodeTransporteurSap))
            {
                return Results.BadRequest(new { message = "Aucune information a modifier n'a ete fournie." });
            }

            const string updateSql = """
                DECLARE @CurrentStep int;
                DECLARE @HasFirstWeigh bit = 0;
                DECLARE @IsRendu bit = 0;
                DECLARE @ResolvedPTAC decimal(18, 3);
                DECLARE @ResolvedTARE decimal(18, 3);
                DECLARE @ResolvedTruckType nvarchar(255);
                DECLARE @ResolvedTransporteurName nvarchar(255);
                DECLARE @ResolvedCodeTransporteurSap nvarchar(100);

                SELECT
                    @CurrentStep = ISNULL(l.Step, 0),
                    @HasFirstWeigh = CASE WHEN l.PremierePoid IS NOT NULL OR l.PabEntryAt IS NOT NULL THEN 1 ELSE 0 END,
                    -- Rendu (CFR) = mode delivery sur la commande liée (commerciale ou portail).
                    @IsRendu = CASE WHEN LOWER(LTRIM(RTRIM(ISNULL(co.ModeDelivraison, o.ModeDelivraison)))) = 'delivery' THEN 1 ELSE 0 END
                FROM dbo.Ecare_Order_Legend l
                LEFT JOIN dbo.Ecare_CommercialOrders co ON co.Id = l.CommercialOrderId
                LEFT JOIN dbo.Orders o ON o.Id = l.OrderId
                WHERE l.Id = @Id;

                IF @CurrentStep IS NULL
                BEGIN
                    SELECT CAST(0 AS int) AS ResultCode;
                    RETURN;
                END

                IF @CurrentStep > 1
                BEGIN
                    SELECT CAST(-2 AS int) AS ResultCode;
                    RETURN;
                END

                -- Changement de transporteur : commandes Rendu (CFR) uniquement, avant 1ère pesée.
                IF (NULLIF(@TransporteurName, '') IS NOT NULL OR NULLIF(@CodeTransporteurSap, '') IS NOT NULL)
                   AND (@IsRendu = 0 OR @HasFirstWeigh = 1)
                BEGIN
                    SELECT CAST(-3 AS int) AS ResultCode;
                    RETURN;
                END

                IF NULLIF(@Matricule, '') IS NOT NULL
                BEGIN
                    SELECT TOP (1)
                        @ResolvedPTAC = PTAC,
                        @ResolvedTARE = TARE,
                        @ResolvedTruckType = TruckType
                    FROM dbo.Ecare_ClientEquipements
                    WHERE LTRIM(RTRIM(ISNULL(Matricule, ''))) = @Matricule
                    ORDER BY
                        CASE WHEN ISNULL(IsClient, 0) = 0 AND ISNULL(IsTransporteur, 0) = 0 AND ISNULL(IsDriver, 0) = 0 THEN 0 ELSE 1 END,
                        Id DESC;

                    -- Transporteur lié au matricule (équipement transporteur) : fallback
                    -- automatique si l'utilisateur n'a pas saisi/corrigé le transporteur.
                    SELECT TOP (1)
                        @ResolvedTransporteurName = TransporteurName,
                        @ResolvedCodeTransporteurSap = CodeTransporteurSapCimar
                    FROM dbo.Ecare_ClientEquipements
                    WHERE LTRIM(RTRIM(ISNULL(Matricule, ''))) = @Matricule
                      AND ISNULL(IsTransporteur, 0) = 1
                    ORDER BY Id DESC;
                END

                UPDATE dbo.Ecare_Order_Legend
                SET RFIDCard = COALESCE(NULLIF(@RFIDCard, ''), RFIDCard),
                    Matricule = COALESCE(NULLIF(@Matricule, ''), Matricule),
                    ChauffeurName = COALESCE(NULLIF(@ChauffeurName, ''), ChauffeurName),
                    PermisDeConduite = COALESCE(NULLIF(@PermisDeConduite, ''), PermisDeConduite),
                    PTAC = COALESCE(@ResolvedPTAC, PTAC),
                    TARE = COALESCE(@ResolvedTARE, TARE),
                    TypeCamion = COALESCE(NULLIF(@ResolvedTruckType, ''), TypeCamion),
                    TransporteurName = CASE WHEN @IsRendu = 1
                        THEN COALESCE(NULLIF(@TransporteurName, ''), NULLIF(@ResolvedTransporteurName, ''), TransporteurName)
                        ELSE TransporteurName END,
                    CodeTransporteurSap = CASE WHEN @IsRendu = 1
                        THEN COALESCE(NULLIF(@CodeTransporteurSap, ''), NULLIF(@ResolvedCodeTransporteurSap, ''), CodeTransporteurSap)
                        ELSE CodeTransporteurSap END
                WHERE Id = @Id
                  AND ISNULL(Step, 0) <= 1;

                IF COL_LENGTH('dbo.Ecare_Order_Legend', 'RfidHex') IS NOT NULL
                BEGIN
                    EXEC sp_executesql
                        N'UPDATE dbo.Ecare_Order_Legend SET RfidHex = COALESCE(NULLIF(@RfidHex, ''''), RfidHex) WHERE Id = @Id AND ISNULL(Step, 0) <= 1',
                        N'@Id int, @RfidHex nvarchar(100)',
                        @Id = @Id,
                        @RfidHex = @RfidHex;
                END

                UPDATE co
                SET CarteSLV = COALESCE(NULLIF(@RFIDCard, ''), co.CarteSLV),
                    RfidHex = COALESCE(NULLIF(@RfidHex, ''), co.RfidHex),
                    Matricule = COALESCE(NULLIF(@Matricule, ''), co.Matricule),
                    ChauffeurName = COALESCE(NULLIF(@ChauffeurName, ''), co.ChauffeurName)
                FROM dbo.Ecare_CommercialOrders co
                INNER JOIN dbo.Ecare_Order_Legend l ON l.CommercialOrderId = co.Id
                WHERE l.Id = @Id
                  AND ISNULL(l.Step, 0) <= 1;

                UPDATE o
                SET CarteSLV = COALESCE(NULLIF(@RFIDCard, ''), o.CarteSLV),
                    PlaqueCamion = COALESCE(NULLIF(@Matricule, ''), o.PlaqueCamion),
                    ChauffeurNom = COALESCE(NULLIF(@ChauffeurName, ''), o.ChauffeurNom),
                    PermisDeConduire = COALESCE(NULLIF(@PermisDeConduite, ''), o.PermisDeConduire)
                FROM dbo.Orders o
                INNER JOIN dbo.Ecare_Order_Legend l ON l.OrderId = o.Id
                WHERE l.Id = @Id
                  AND ISNULL(l.Step, 0) <= 1;

                SELECT CAST(1 AS int) AS ResultCode;
                """;

            var updated = await conn.QuerySingleAsync<int>(
                new CommandDefinition(updateSql, new
                {
                    Id = id,
                    RFIDCard = newCard,
                    RfidHex = newHex,
                    Matricule = newMatricule,
                    ChauffeurName = newChauffeurName,
                    PermisDeConduite = newPermisDeConduite,
                    TransporteurName = newTransporteurName,
                    CodeTransporteurSap = newCodeTransporteurSap
                }, cancellationToken: ct));

            if (updated == 0)
                return Results.NotFound(new { message = "Document introuvable." });

            if (updated == -2)
                return Results.Conflict(new { message = "Modification autorisee uniquement aux etapes 0 et 1." });

            if (updated == -3)
                return Results.Conflict(new { message = "Le changement de transporteur est reserve aux commandes Rendu (CFR) avant la premiere pesee." });

            return Results.Ok(new
            {
                id,
                rfidCard = newCard,
                rfidHex = newHex,
                matricule = newMatricule,
                chauffeurName = newChauffeurName,
                permisDeConduite = newPermisDeConduite,
                transporteurName = newTransporteurName,
                codeTransporteurSap = newCodeTransporteurSap,
                message = "Informations chauffeur et carte du document mises a jour avec succes."
            });
        })
        .WithName("UpdateLegendDocumentRfidCard")
        .WithTags("Legend")
        .WithSummary("Update chauffeur, matricule and RFID card on a step 0 legend document and linked command records")
        .RequireAuthorization("Perm:Rfid.Write");

        app.MapPut("/api/legend/{id:int}/annulation-commercial", async (
            int id,
            UpdateCommercialAnnulationRequest body,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var cmd = new UpdateCommercialAnnulationCommand(
                Id: id,
                AnnulationCommercial: body.AnnulationCommercial,
                MotifAnnulationCommercial: body.MotifAnnulationCommercial,
                UserIdAnnulationCommercial: body.UserIdAnnulationCommercial
            );

            var result = await mediator.Send(cmd, ct);

            if (!result.Success)
                return Results.BadRequest(result);

            return Results.Ok(result.Value);
        })
        .WithName("UpdateCommercialAnnulation")
        .WithTags("Legend")
        .RequireAuthorization("Perm:Commands.Write");

        app.MapGet("/api/legend/{id:int}", async (
            int id,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var result = await mediator.Send(new GetLegendByIdQuery(id), ct);

            if (!result.Success)
                return Results.NotFound(new { message = result.Value });

            return Results.Ok(result.Value);
        })
        .WithName("GetLegendById")
        .WithTags("Legend")
        .RequireAuthorization("Perm:Reports.Read");

        app.MapPost("/api/admin/raw-sql", async (
            RawSqlRequest request,
            IDbConnectionFactory factory,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Sql))
                return Results.BadRequest(new { message = "SQL query is required." });

            using var conn = factory.Create();
            if (conn.State != System.Data.ConnectionState.Open)
                await ((dynamic)conn).OpenAsync(ct);

            try
            {
                var sql = request.Sql.Trim();
                var upperSql = sql.ToUpperInvariant();

                // SELECT → return rows
                if (upperSql.StartsWith("SELECT"))
                {
                    var rows = await conn.QueryAsync(new CommandDefinition(sql, cancellationToken: ct));
                    var list = rows.Cast<IDictionary<string, object>>().ToList();
                    return Results.Ok(new { rowCount = list.Count, rows = list });
                }

                // INSERT / UPDATE / DELETE / others → return affected rows
                var affected = await conn.ExecuteAsync(new CommandDefinition(sql, cancellationToken: ct));
                return Results.Ok(new { affectedRows = affected, message = "Query executed successfully." });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { message = ex.Message, detail = ex.ToString() });
            }
        })
        .WithName("AdminRawSql")
        .WithTags("Admin")
        .WithSummary("Execute a raw SQL query against the database (admin use only)")
        .RequireAuthorization("Perm:Admin.RawSql");


        app.MapPost("/ecare/client-equipements", async (
            SaveClientEquipementRequest request,
            IMediator mediator,
            CancellationToken ct) =>
        {
            try
            {
                var result = await mediator.Send(new SaveClientEquipementCommand(request), ct);
                return Results.Created($"/ecare/client-equipements/{result.ClientEquipementId}", result);
            }
            catch (InvalidOperationException ex)
            {
                return Results.Conflict(new { message = ex.Message });
            }
        })
        .WithName("SaveEcareClientEquipement")
        .WithTags("Ecare")
        .RequireAuthorization("Perm:Rfid.Write");


        app.MapPost("/api/pab/trigger/{type}", async (
    string type,
    [FromBody] JsonElement payload,
    PabUnifiedInboundHandler handler,
    CancellationToken ct) =>
        {
            bool isExit = type.Equals("exit", StringComparison.OrdinalIgnoreCase);
            await handler.HandleAsync(payload, ct);
            return Results.Ok();
        }).WithName("Test Commande")
        .WithTags("Test Endpoint");

        return app;
    }

    private static string NormalizeCardNumber(string? value)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.EndsWith('*'))
            trimmed = trimmed[..^1];

        return trimmed.Trim();
    }

    private static string AppendDisabledSuffix(string value)
    {
        var normalized = NormalizeCardNumber(value);
        return string.IsNullOrWhiteSpace(normalized) ? normalized : $"{normalized}*";
    }

    private static string NormalizeSql(string columnExpression) => $"""
        CASE
            WHEN RIGHT(LTRIM(RTRIM(ISNULL({columnExpression}, ''))), 1) = '*'
                THEN LEFT(LTRIM(RTRIM(ISNULL({columnExpression}, ''))), LEN(LTRIM(RTRIM(ISNULL({columnExpression}, '')))) - 1)
            ELSE LTRIM(RTRIM(ISNULL({columnExpression}, '')))
        END
        """;

    public sealed record AppLogsQueryParams(
        int? PageNumber,
        int? PageSize,
        string? Event,
        string? Stage,
        int? StatusCode,
        bool? IsSuccess,
        Guid? TraceId,
        string? Slv,
        string? Matricule,
        DateTime? FromUtc,
        DateTime? ToUtc,
        string? Search,
        bool? IncludeBodies
    );

    public sealed class LegendQueryParams
    {
        public DateTime? DateFrom { get; init; }
        public DateTime? DateTo { get; init; }
        public int? HourFrom { get; init; }
        public int? HourTo { get; init; }
        public int MaxStep { get; init; } = 5;
        public string? Matricule { get; init; }
        public string? RFIDCard { get; init; }
        public string? Chantier { get; init; }
        public string? Produit1 { get; init; }
        public string? TypeProduit { get; init; }
        public int? Step { get; init; }
        public string? DeliveryStatus { get; init; }
        public bool? HasCreditOverrun { get; init; }
    }

    public sealed class RawSqlRequest
    {
        public string Sql { get; set; } = string.Empty;
    }

    public sealed class UpdateLegendDocumentCardRequest
    {
        public int? TagId { get; set; }
        public string? RFIDCard { get; set; }
        public string? RfidHex { get; set; }
        public string? Matricule { get; set; }
        public string? ChauffeurName { get; set; }
        public string? PermisDeConduite { get; set; }
        // Modification d'affectation CFR (Rendu) avant 1ère pesée : transporteur
        // vérifié/corrigé par l'utilisateur. Ignorés/refusés pour les commandes Départ.
        public string? TransporteurName { get; set; }
        public string? CodeTransporteurSap { get; set; }
    }

    public sealed class UpdateCommercialAnnulationRequest
    {
        public int? AnnulationCommercial { get; set; }
        public string? MotifAnnulationCommercial { get; set; }
        public string? UserIdAnnulationCommercial { get; set; }
    }

    public sealed class EcareTagRequest
    {
        public string? CarteSLV { get; set; }
        public string? RfidHex { get; set; }
    }

    public sealed class CardAssignRequest
    {
        public int ClientEquipementId { get; set; }
        public int NewTagId { get; set; }
        public bool ReplacePermanentCard { get; set; }
    }

    public sealed class ClientEquipementUpdateRequest
    {
        public string? CarteSLV { get; set; }
        public string? ClientName { get; set; }
        public string? Matricule { get; set; }
        public string? ChauffeurName { get; set; }
        public string? RfidHex { get; set; }
        public string? CodeClientSAP { get; set; }
        public string? Status { get; set; }
        public string? Type { get; set; }
        public int? PlombsNumber { get; set; }
        public decimal? PTAC { get; set; }
        public decimal? TARE { get; set; }
        public int? IsClient { get; set; }
        public int? IsTransporteur { get; set; }
        public int? IsDriver { get; set; }
        public string? TransporteurName { get; set; }
        public string? CodeTransporteurSap { get; set; }
        public string? CodeTruckSap { get; set; }
        public string? CodeTransporteurSapCimar { get; set; }
        public string? TruckType { get; set; }
        public string? PermisConducteur { get; set; }
    }

    public sealed class VehicleRequest
    {
        public string? Matricule { get; set; }
        public decimal PTAC { get; set; }
        public decimal TARE { get; set; }
        public string? TruckType { get; set; }
        public string? CodeTruckSap { get; set; }
        public string? Status { get; set; }

        /// <summary>client | transporteur (required).</summary>
        public string? OwnerType { get; set; }
        public string? CodeClientSAP { get; set; }
        public string? ClientName { get; set; }
        public string? CodeTransporteurSap { get; set; }
        public string? CodeTransporteurSapCimar { get; set; }
        public string? TransporteurName { get; set; }

        public VehicleOwnerInput ToOwnerInput() =>
            new(OwnerType, CodeClientSAP, ClientName, CodeTransporteurSap, CodeTransporteurSapCimar, TransporteurName);
    }

    private sealed class CardTagRow
    {
        public int Id { get; set; }
        public string? CarteSLV { get; set; }
        public string? RfidHex { get; set; }
    }

    private sealed class CardEquipmentRow
    {
        public int Id { get; set; }
        public string? CarteSLV { get; set; }
        public string? RfidHex { get; set; }
        public string? Status { get; set; }
    }

    private sealed class ActiveLegendReference
    {
        public int Id { get; set; }
        public int? OrderId { get; set; }
        public int? CommercialOrderId { get; set; }
    }

    private static string NormalizeMatricule(string? value)
    {
        var raw = value?.Trim().ToUpperInvariant() ?? string.Empty;
        if (raw.Length == 0)
            return string.Empty;

        var compact = new string(raw.Where(char.IsLetterOrDigit).ToArray());
        var firstLetterIndex = compact.ToList().FindIndex(char.IsLetter);
        if (firstLetterIndex <= 0 || firstLetterIndex >= compact.Length - 1)
            return raw;

        var prefix = compact[..firstLetterIndex];
        var letter = compact[firstLetterIndex].ToString();
        var suffix = compact[(firstLetterIndex + 1)..];

        if (!prefix.All(char.IsDigit) || !suffix.All(char.IsDigit))
            return raw;

        return $"{prefix}.{letter}.{suffix}";
    }
}
