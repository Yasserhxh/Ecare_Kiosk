using Azure.Storage.Blobs;
using Ecare.Api.Endpoints;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using Ecare.Api.Extensions;
using Ecare.Api.Security;
using Ecare.Application;
using Ecare.Application.Auth.Services;
using Ecare.Application.Pipelines;
using Ecare.Application.Queries;
using Ecare.Application.Queries.PartnerTruck;
using Ecare.Domain.Entities;
using Ecare.Domain.ValueObjects;
using Ecare.Infrastructure;
using Ecare.Infrastructure.Persistence;
using Ecare.Infrastructure.Storage;
using Ecare.Shared;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Identity.Web;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Identity;
using Microsoft.Azure.SignalR.Management;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using Ecare.Api.HostedServices;
using Ecare.Application.Services.Sync;
using Ecare.Domain.Inerface.Sync;
using Ecare.Infrastructure.Repositories.Sync;
using Ecare.Infrastructure.Services.Sync;

try
{
    var builder = WebApplication.CreateBuilder(args);

    // Secrets hors git (dépôt public) : fichier local copié dans le package de publication.
    builder.Configuration.AddJsonFile("appsettings.Secrets.json", optional: true, reloadOnChange: false);
    var cfg = builder.Configuration;

    Console.WriteLine("=== Starting Ecare API ===");

    // ---------------------------------------------------------
    // CORS + Swagger
    // ---------------------------------------------------------
    const string ViteDev = "ViteDev";  // <-- Define this BEFORE using it
    builder.Services.AddCors(options =>
    {
        options.AddPolicy(ViteDev, policy =>
            policy.AllowAnyOrigin()
                  .AllowAnyHeader()
                  .AllowAnyMethod()
                  .SetPreflightMaxAge(TimeSpan.FromHours(1)));
    });

    Console.WriteLine("✓ CORS configured");

    // ---------------------------------------------------------
    // General host config: show all DI problems during startup
    // ---------------------------------------------------------
    builder.Host.UseDefaultServiceProvider(opt =>
    {
        opt.ValidateScopes = true;
        opt.ValidateOnBuild = true;
    });

    Console.WriteLine("✓ Service provider configured");

    builder.Services.Configure<BlobStorageOptions>(
        builder.Configuration.GetSection("BlobStorage"));

    Console.WriteLine("✓ BlobStorageOptions configured");

    // FIX: Proper multi-line lambda syntax
    builder.Services.AddSingleton<BlobServiceClient>(sp =>
    {
        var options = sp.GetRequiredService<IOptions<BlobStorageOptions>>().Value;
        Console.WriteLine($"BlobStorage ConnectionString: {(options.ConnectionString?.Length > 0 ? "Present" : "Missing")}");
        return new BlobServiceClient(options.ConnectionString);
    });

    Console.WriteLine("✓ BlobServiceClient registered");

    builder.Services.AddScoped<IBlobStorageService, BlobStorageService>();

    Console.WriteLine("✓ IBlobStorageService registered");

    // Product images live in a private container the browser cannot reach (account firewall):
    // handlers rewrite EcareCiments.ImageUrl to the /catalog/images proxy of this API.
    // The public base URL is mandatory (fail fast): SignalR-driven handlers run outside any
    // HTTP request, so it cannot be derived from the incoming request.
    builder.Services.AddOptions<ProductImagesOptions>()
        .Bind(builder.Configuration.GetSection(ProductImagesOptions.SectionName))
        .ValidateDataAnnotations()
        .ValidateOnStart();
    builder.Services.AddSingleton(sp => ProductImageBlobClient.Create(
        sp.GetRequiredService<IOptions<ProductImagesOptions>>().Value,
        sp.GetRequiredService<BlobServiceClient>()));
    builder.Services.AddScoped<IProductImageUrlResolver, ProductImageUrlResolver>();

    // Anonymous image proxy: cap per client so a scraper cannot hammer the storage account.
    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.AddPolicy(ProductImageRateLimit.PolicyName, httpContext =>
            RateLimitPartition.GetFixedWindowLimiter(
                httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = ProductImageRateLimit.PermitLimitPerWindow,
                    Window = ProductImageRateLimit.Window,
                    QueueLimit = 0
                }));
    });

    // ---------------------------------------------------------
    // Swagger
    // ---------------------------------------------------------
    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen(c =>
    {
        c.SwaggerDoc("v1", new() { Title = "Ecare API", Version = "v1" });

        c.AddSecurityDefinition("Bearer", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
        {
            Name = "Authorization",
            Type = Microsoft.OpenApi.Models.SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            In = Microsoft.OpenApi.Models.ParameterLocation.Header,
            Description = "Enter your JWT token. Example: Bearer {token}"
        });

        c.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
        {
            {
                new Microsoft.OpenApi.Models.OpenApiSecurityScheme
                {
                    Reference = new Microsoft.OpenApi.Models.OpenApiReference
                    {
                        Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                        Id = "Bearer"
                    }
                },
                Array.Empty<string>()
            }
        });
    });

    Console.WriteLine("✓ Swagger configured");

    // ---------------------------------------------------------
    // MediatR + Validation Pipelines
    // ---------------------------------------------------------
    builder.Services.AddMediatR(m => m.RegisterServicesFromAssemblyContaining<IAssemblyMarker>());
    builder.Services.AddValidatorsFromAssemblyContaining<IAssemblyMarker>();
    builder.Services.AddTransient(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
    builder.Services.AddTransient(typeof(IPipelineBehavior<,>), typeof(LoggingBehavior<,>));

    Console.WriteLine("✓ MediatR configured");

    // ---------------------------------------------------------
    // Persistence (EF Core + Dapper UnitOfWork)
    // ---------------------------------------------------------
    builder.Services.AddDbContext<EcareDbContext>(options =>
        options.UseSqlServer(
            cfg.GetConnectionString("SqlServer"),
            b => b.MigrationsAssembly(typeof(EcareDbContext).Assembly.FullName)));

    builder.Services.AddSingleton<IDbConnectionFactory>(_ =>
        new SqlConnectionFactory(cfg.GetConnectionString("SqlServer")!));

    builder.Services.AddScoped<IUnitOfWork, DapperUnitOfWork>();
    builder.Services.AddSingleton<Ecare.Api.Logging.IAppLogWriter, Ecare.Api.Logging.AppLogWriter>();

    Console.WriteLine("✓ Database configured");

    // ---------------------------------------------------------
    // Auto-register Repositories + Infrastructure services
    // ---------------------------------------------------------
    builder.Services.AddRepositories();
    builder.Services.AddInfrastructureServices();

    Console.WriteLine("✓ Repositories registered");

    // ---------------------------------------------------------
    // Identity & Authentication
    // ---------------------------------------------------------
    builder.Services.AddIdentity<ApplicationUser, ApplicationRole>(options =>
    {
        options.User.RequireUniqueEmail = true;
    })
        .AddEntityFrameworkStores<EcareDbContext>()
        .AddDefaultTokenProviders();

    var authBuilder = builder.Services.AddAuthentication(options =>
    {
        options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        options.DefaultScheme = JwtBearerDefaults.AuthenticationScheme;
    })
        .AddJwtBearer(options =>
        {
            options.RequireHttpsMetadata = false;
            options.SaveToken = true;

            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                ValidIssuer = cfg["Jwt:Issuer"],
                ValidAudience = cfg["Jwt:Audience"],
                IssuerSigningKey = new SymmetricSecurityKey(
                    Encoding.UTF8.GetBytes(cfg["Jwt:Key"]!)
                ),
                ClockSkew = TimeSpan.Zero
            };
        });

    // ---------------------------------------------------------
    // Azure AD OpenID Connect scheme (for SSO login dance only).
    // Guarded: a missing ClientID must NOT crash local boot.
    // JWT stays the default authenticate/challenge scheme for API calls.
    // ---------------------------------------------------------
    if (!string.IsNullOrWhiteSpace(cfg["AzureAd:ClientID"]))
    {
        authBuilder.AddMicrosoftIdentityWebApp(
            configureMicrosoftIdentityOptions: options =>
            {
                options.Instance = cfg["AzureAd:Instance"]!;
                options.TenantId = cfg["AzureAd:TenantID"];
                options.ClientId = cfg["AzureAd:ClientID"];
                options.ClientSecret = cfg["AzureAd:ClientSecret"];
                options.CallbackPath = cfg["AzureAd:CallbackUrl"];               // /signin-oidc
                options.SignedOutCallbackPath = cfg["AzureAd:SigoutcallbackUrl"]; // /signout-oidc
                options.SignInScheme = Microsoft.AspNetCore.Identity.IdentityConstants.ExternalScheme;
            },
            configureCookieAuthenticationOptions: null,
            openIdConnectScheme: "OpenIdConnect",
            cookieScheme: "EcareSsoCookie",
            displayName: null);
        Console.WriteLine("✓ SSO Azure AD (OpenID Connect) configuré");
    }
    else
    {
        Console.WriteLine("⚠ SSO non configuré (AzureAd:ClientID manquant)");
    }

    builder.Services.AddAuthorization();
    builder.Services.AddSingleton<IAuthorizationPolicyProvider, Ecare.Api.Security.PermissionPolicyProvider>();
    builder.Services.AddSingleton<IAuthorizationHandler, Ecare.Api.Security.PermissionAuthorizationHandler>();
    builder.Services.AddMemoryCache(); // used by the SSO one-time-code store (Task 6)
    builder.Services.AddScoped<JwtTokenService>();
    builder.Services.AddScoped<SsoCallbackService>();
    builder.Services.AddSingleton<OneTimeCodeStore>();

    Console.WriteLine("✓ Authentication configured");

    // ---------------------------------------------------------
    // Azure SignalR setup
    // ---------------------------------------------------------
    builder.Services.AddSingleton<ServiceManager>(sp =>
    {
        var cs = cfg.GetConnectionString("AzureSignalR")
            ?? throw new InvalidOperationException("ConnectionStrings:AzureSignalR missing");
        return new ServiceManagerBuilder()
            .WithOptions(o => o.ConnectionString = cs)
            .BuildServiceManager();
    });

    builder.Services.AddSignalRListeners(cfg);

    Console.WriteLine("✓ SignalR configured");
    builder.Services.AddScoped<IExternalDeliverySyncService, ExternalDeliverySyncService>();
    builder.Services.AddScoped<IOrderLegendSyncRepository, OrderLegendSyncRepository>();
    builder.Services.AddScoped<ISyncExecutionLockProvider, SqlSyncExecutionLockProvider>();
    builder.Services.AddHttpClient<IClientLivraisonApi, ClientLivraisonApi>(client =>
    {
        client.BaseAddress = new Uri("https://app-emea-we-dssprod-dss-001.azurewebsites.net/");
        client.Timeout = TimeSpan.FromSeconds(60);
    });

    // Synchro SAP des commandes offline (page Flow) relayée au web-api SapOfflineController.
    // 200 s : sous la limite de 230 s d'App Service pour la requête Flow → kiosque.
    builder.Services.AddHttpClient<Ecare.Application.OfflineOrders.IOfflineSyncProxy, Ecare.Application.OfflineOrders.OfflineSyncProxy>(client =>
    {
        client.BaseAddress = new Uri("https://app-emea-we-dssprod-dss-001.azurewebsites.net/");
        client.Timeout = TimeSpan.FromSeconds(200);
    });

    // Named client used by UpdateSecondWeightHandler and ReprintBonLivraisonHandler.
    // 100 s : la création de livraison SAP + récupération du BL dépasse souvent 15 s
    // en fonctionnement NORMAL (constaté en prod le 01/10/2026 : BL non créés alors
    // que SAP répondait). Quand SAP est réellement down, l'échec est quasi immédiat
    // (connexion refusée) — le chemin provisoire du mode offline reste le filet de
    // sécurité en cas d'échec, pas un couperet à 15 s qui coupe des appels sains.
   // builder.Services.AddHttpClient("SapShipment", c => c.Timeout = TimeSpan.FromSeconds(100));
    builder.Services.AddHttpClient("SapShipment");

    builder.Services.AddHostedService<OrderLegendSyncBackgroundService>();

    // ---------------------------------------------------------
    // Alerte « camion en dépassement (> 75 min dans l'usine) »
    // E-mail via Azure AD / Microsoft Graph (même app registration que mycimar-web-client).
    // Registration conditionnelle : si les identifiants Graph sont absents, on n'enregistre
    // ni le client MSAL ni le worker → l'app démarre normalement (pas de crash au boot).
    // ---------------------------------------------------------
    var overstayEnabled = cfg.GetValue("OverstayAlert:Enabled", true);
    var mailClientId = cfg["AzureAdMail:ClientId"];
    if (overstayEnabled && !string.IsNullOrWhiteSpace(mailClientId))
    {
        builder.Services.Configure<Ecare.Application.Services.Alerts.OverstayAlertOptions>(
            cfg.GetSection("OverstayAlert"));
        builder.Services.AddSingleton<Microsoft.Identity.Client.IConfidentialClientApplication>(_ =>
            Microsoft.Identity.Client.ConfidentialClientApplicationBuilder
                .Create(mailClientId)
                .WithClientSecret(cfg["AzureAdMail:ClientSecret"])
                .WithAuthority(new Uri($"https://login.microsoftonline.com/{cfg["AzureAdMail:TenantId"]}"))
                .Build());
        builder.Services.AddSingleton<Ecare.Infrastructure.Email.IEmailSender, Ecare.Infrastructure.Email.GraphEmailSender>();
        builder.Services.AddHostedService<OverstayAlertBackgroundService>();
        Console.WriteLine("✓ Alerte dépassement camion activée");
    }
    else
    {
        Console.WriteLine("⚠ Alerte dépassement camion NON activée (OverstayAlert:Enabled=false ou AzureAdMail:ClientId manquant)");
    }

    // ---------------------------------------------------------
    // Build + middleware
    // ---------------------------------------------------------
    Console.WriteLine("✓ Building application...");
    var app = builder.Build();

    Console.WriteLine("✓ Application built successfully");

    app.UseExceptionHandler(errorApp =>
    {
        errorApp.Run(async context =>
        {
            var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("GlobalException");
            var feature = context.Features.Get<IExceptionHandlerFeature>();
            var error = feature?.Error;

            if (error is not null)
            {
                logger.LogError(error, "Unhandled exception for {Method} {Path}", context.Request.Method, context.Request.Path);
            }

            context.Response.StatusCode = 500;
            context.Response.ContentType = "application/json";

            // TEMP DIAGNOSTIC — remove once the root cause is found.
            // Full exception is exposed ONLY when ?diag=<token> matches env var DIAG_ERROR_TOKEN.
            // With no token set (or a wrong value) behaviour is unchanged (generic message).
            var diagToken = Environment.GetEnvironmentVariable("DIAG_ERROR_TOKEN");
            var showDetails = error is not null
                && !string.IsNullOrEmpty(diagToken)
                && context.Request.Query["diag"] == diagToken;

            if (showDetails)
            {
                await context.Response.WriteAsJsonAsync(new
                {
                    message = "Une erreur interne est survenue.",
                    type = error!.GetType().FullName,
                    detail = error.Message,
                    innerType = error.InnerException?.GetType().FullName,
                    inner = error.InnerException?.Message,
                    stack = error.ToString()
                });
                return;
            }

            await context.Response.WriteAsJsonAsync(new
            {
                message = "Une erreur interne est survenue."
            });
        });
    });

    app.UseSwagger();
    app.UseSwaggerUI();
    app.UseCors(ViteDev);
    app.UseRateLimiter();

    app.UseAuthentication();
    app.UseAuthorization();

    // ---------------------------------------------------------
    // Map all endpoints
    // ---------------------------------------------------------
    app.MapKioskEndpoints();
    app.MapOrderEndpoints();
    app.MapPabEndpoints();
    app.MapQueueEndpoints();
    app.MapFluxEndpoints();
    app.MapOtherEndpoints();
    app.MapLigneEndpoints();
    app.MapDeviceEndpoints();
    app.MapEcareEngineEndpoints();
    app.MapAuthEndpoints();
    // I2: Validate Spa:BaseUrl is present at startup so a missing key fails fast with a clear message
    // rather than an NRE per-request in /auth/sso/complete.
    _ = app.Configuration["Spa:BaseUrl"]
        ?? throw new InvalidOperationException("Spa:BaseUrl is required for SSO (appsettings.json or env var).");
    app.MapSsoEndpoints();
    app.MapBlobEndpoints();
    app.MapDriversEndpoints();
    app.MapTruckEndpoints();
    app.MapPartnerEndpoints();
    app.MapMobileAppEndpoints();
    app.MapCementMatrixEndpoints();
    app.MapLegendOrderEndpoints();
    app.MapPartnerTruckEndpoints();
    app.MapChantierEndpoints();
    app.MapProduitEndpoints();
    app.MapOfflineOrderEndpoints();

    app.MapGet("/time", () =>
    {
        return new
        {
            ServerLocalTime = DateTime.Now,
            ServerUtc = DateTime.UtcNow,
            Timezone = TimeZoneInfo.Local.StandardName
        };
    });


    app.MapGet("mobile/charging/details/{fluxid:int}", async (
            int fluxid,
            ISender sender,
            CancellationToken ct) =>
    {
        var query = new GetChargingDetailsQuery(fluxid);
        var result = await sender.Send(query, ct);

        if (!result.Success)
        {
            return Results.BadRequest(new
            {
                success = false,
                message = result.Error
            });
        }

        return Results.Ok(new
        {
            success = true,
            data = result.Value
        });
    })
        .WithName("GetMobileChargingDetails");

   




    app.Run();
}
catch (Exception ex)
{
    Console.WriteLine($"!!! STARTUP FAILED !!!");
    Console.WriteLine($"Exception: {ex.GetType().Name}");
    Console.WriteLine($"Message: {ex.Message}");
    Console.WriteLine($"Stack Trace: {ex.StackTrace}");

    if (ex.InnerException != null)
    {
        Console.WriteLine($"Inner Exception: {ex.InnerException.Message}");
    }

    throw;
}
