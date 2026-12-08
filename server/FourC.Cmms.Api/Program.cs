using System.Text.Json.Serialization;
using FourC.Cmms.Api.Features;
using FourC.Cmms.Api.Features.Specifications;
using FourC.Cmms.Api.Features.StockOptimisation;
using FourC.Cmms.Api.Infrastructure;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Files;
using FourC.Cmms.Core.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Scalar.AspNetCore;

// The 4CSQL import machine (0.29.7): the same image started with "legacy-import --job <id>" (AWS) or "legacy-import --poll" (docker compose's
// import profile) runs checks and imports instead of the web server, and never builds the web host.
if (args is ["legacy-import", ..])
{
    Environment.ExitCode = await FourC.Cmms.Api.Features.LegacyImportCommand.RunAsync(args);
    return;
}

var builder = WebApplication.CreateBuilder(args);
var services = builder.Services;

services.AddHttpContextAccessor();
services.AddMemoryCache();
// The request's tenant context, unless the scope works for one person away from a request (0.36.0: AsPerson, scheduled e-mails).
services.AddScoped<HttpTenantContext>();
services.AddScoped<FourC.Cmms.Api.Features.Dashboards.TenantContextOverride>();
services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<FourC.Cmms.Api.Features.Dashboards.TenantContextOverride>().Context ?? sp.GetRequiredService<HttpTenantContext>());
services.AddDbContext<CmmsDbContext>(o => o.UseSqlServer(DatabaseConnection.Build(builder.Configuration),
    sql => sql.EnableRetryOnFailure(3).UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery)));

services.AddIdentityCore<AppUser>(o =>
    {
        o.User.RequireUniqueEmail = true;
        o.Password.RequiredLength = 8;
        o.Password.RequireNonAlphanumeric = false;
        // 8 tries, 10 minutes; wrong codes and passwords at sign-in are counted with the same numbers (TwoStepUser.CountFailureAsync, 0.30.0).
        o.Lockout.MaxFailedAccessAttempts = TwoStepUser.MaxFailedAttempts;
        o.Lockout.DefaultLockoutTimeSpan = TwoStepUser.LockFor;
        // 0.30.0: store schema 3 adds the passkeys table (passkey sign-in ships in 0.30.0). CmmsDbContext pins the same version in its model.
        o.Stores.SchemaVersion = CmmsDbContext.IdentitySchema;
    })
    .AddEntityFrameworkStores<CmmsDbContext>()
    .AddSignInManager()
    .AddClaimsPrincipalFactory<AppClaimsFactory>()
    .AddDefaultTokenProviders();

// Passkeys (0.30.0): bound to App:PublicUrl's host (the request's when it isn't set), the person always verified, the page's origin the site's own.
services.AddOptions<IdentityPasskeyOptions>().Configure<IConfiguration>(PasskeyEndpoints.Configure);

// The master key and the keys derived from it (0.30.0); a master key shorter than 32 characters stops the start.
var securityKeys = SecurityKeys.FromConfig(builder.Configuration);
services.AddSingleton(securityKeys);

// Sign-in cookies are encrypted with keys kept in the database, so sessions survive restarts and redeployments. The keys themselves are
// encrypted with a key from the master key (0.30.0), so the table alone opens nothing.
services.AddDataProtection().SetApplicationName("FourC.Cmms").PersistKeysToDbContext<CmmsDbContext>().ProtectKeysWithMasterKey(securityKeys);

// A request carrying an API key (0.26.0) is signed in by the key, never by a cookie it also carries; everything else by the cookie.
services.AddAuthentication(ApiKeyAuth.Smart)
    .AddPolicyScheme(ApiKeyAuth.Smart, null, o => o.ForwardDefaultSelector = http => ApiKeyAuth.Read(http.Request) is not null ? ApiKeyAuth.Scheme : IdentityConstants.ApplicationScheme)
    .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, ApiKeyHandler>(ApiKeyAuth.Scheme, null);
services.AddAuthentication().AddIdentityCookies();
services.AddApiKeyLimits(builder.Configuration);
services.AddAbuseLimits(builder.Configuration);
// The client console's operators (0.29.4): their own cookie schemes and policies, never a client's; and the optional network allow-list.
services.AddOperatorAuth(builder.Configuration);
// The sign-in gate's pending ticket (0.30.0): cookie cmx.2step on /api/auth/two-step only, 5 minutes, between the password and the second step.
services.AddSignInGate();
services.ConfigureApplicationCookie(o =>
{
    o.Cookie.Name = "cmms.auth";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Lax;
    o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    o.ExpireTimeSpan = Sessions.DefaultLifetime;
    o.SlidingExpiration = true;
    o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
    // The security-stamp check (Identity's default), then the device session (signed-out devices stop working).
    o.Events.OnValidatePrincipal = async ctx =>
    {
        // The person's site limits first: the checks below open the request's database context, which takes its filters from them.
        await Access.EstablishAsync(ctx.HttpContext, ctx.Principal);
        await SecurityStampValidator.ValidatePrincipalAsync(ctx);
        if (ctx.Principal is not null) await Sessions.ValidateAsync(ctx);
    };
});
services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.FromMinutes(5));

services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
services.AddScoped<IAuthorizationHandler, PermissionHandler>();
services.AddSingleton<PermissionService>();
services.AddScoped<FourC.Cmms.Api.Features.Dashboards.ReportRunner>();
services.AddScoped<FourC.Cmms.Api.Features.Dashboards.KpiService>();
services.AddSingleton<AccessService>();
services.AddAuthorization(OperatorAuth.AddPolicies);

switch (builder.Configuration["Storage:Provider"]?.ToLowerInvariant())
{
    case "azureblob": services.AddSingleton<IFileStorage, AzureBlobFileStorage>(); break;
    case "s3": services.AddSingleton<IFileStorage, S3FileStorage>(); break;
    default: services.AddSingleton<IFileStorage, LocalFileStorage>(); break;
}

// Uploaded 4CSQL backups (0.29.7): the imports bucket when Import:Bucket is set, else the app's own disk (local development and tests).
FourC.Cmms.Api.Features.BackupStoreSetup.AddBackupStore(services, builder.Configuration);
// The live 4CSQL link's details (0.45.0): Secrets Manager on AWS, a folder next to the uploaded backups locally and in tests.
FourC.Cmms.Api.Features.LegacyLinkSecretsSetup.AddLegacyLinkSecrets(services, builder.Configuration);
// The 4CSQL import machine (0.29.7): a Fargate task per job on AWS (Import:Runner = Ecs); locally the compose import service polls for the
// jobs the scheduler marks Starting. The scheduler starts one check or import at a time and watches it; a singleton so the console can
// wake it and tests can run it.
if (string.Equals(builder.Configuration["Import:Runner"], "Ecs", StringComparison.OrdinalIgnoreCase))
    services.AddSingleton<FourC.Cmms.Api.Features.IImportMachine>(sp => new FourC.Cmms.Api.Features.EcsImportMachine(sp.GetRequiredService<IConfiguration>()));
else services.AddSingleton<FourC.Cmms.Api.Features.IImportMachine, FourC.Cmms.Api.Features.PollImportMachine>();
services.AddSingleton<FourC.Cmms.Api.Features.LegacyImportScheduler>();
services.AddHostedService(sp => sp.GetRequiredService<FourC.Cmms.Api.Features.LegacyImportScheduler>());

// Behind a proxy that reports the original scheme in its own header (CloudFront: CloudFront-Forwarded-Proto),
// read it so HTTPS requests are recognised and sign-in cookies are marked Secure.
if (builder.Configuration["ForwardedHeaders:ProtoHeaderName"] is { Length: > 0 } protoHeader)
    services.Configure<ForwardedHeadersOptions>(o => o.ForwardedProtoHeaderName = protoHeader);
services.AddHostedService<PmSchedulerService>();
services.AddSingleton<FourC.Cmms.Api.Features.Import.ImportWorker>();
services.AddHostedService(sp => sp.GetRequiredService<FourC.Cmms.Api.Features.Import.ImportWorker>());
// Full organization exports (0.29.4): built in the background, one at a time on each server; a singleton so tests can run it.
services.AddSingleton<OrganizationExportWorker>();
services.AddHostedService(sp => sp.GetRequiredService<OrganizationExportWorker>());
// The past 12 months code check (0.31.0): queued runs are done in the background, one per organization at a time; a singleton so tests can run it.
services.AddSingleton<FourC.Cmms.Api.Features.CodeQuality.CodeCheckRunWorker>();
services.AddHostedService(sp => sp.GetRequiredService<FourC.Cmms.Api.Features.CodeQuality.CodeCheckRunWorker>());
// Nameplate readings (0.32.0): queued readings are read with Claude in the background, one at a time on each server; a singleton so tests can run it.
services.AddSingleton<FourC.Cmms.Api.Features.Specifications.NameplateReadingWorker>();
services.AddHostedService(sp => sp.GetRequiredService<FourC.Cmms.Api.Features.Specifications.NameplateReadingWorker>());
// FMEA proposals (0.39.0): AI drafts and manual readings are made in the background, in two lanes, one proposal each at a time on each server;
// a singleton so tests can run it.
services.AddSingleton<FourC.Cmms.Api.Features.Fmea.FmeaProposalWorker>();
services.AddHostedService(sp => sp.GetRequiredService<FourC.Cmms.Api.Features.Fmea.FmeaProposalWorker>());
// Client deletions (0.29.7): the console starts one, this worker removes the rows in small batches and resumes after a restart; a
// singleton so the console can wake it and tests can run it.
services.AddSingleton<ClientDeletionWorker>();
services.AddHostedService(sp => sp.GetRequiredService<ClientDeletionWorker>());

// E-mail: queued in the database (outbox) and sent by a background job through SES or SMTP. Without a provider and a
// From address, e-mail is unavailable: nothing is queued and Settings says so.
services.Configure<EmailOptions>(builder.Configuration.GetSection("Email"));
// Maps (0.42.0): the background style and the hosts the pages may load it from; blank means maps are not set up on this server.
services.Configure<MapOptions>(builder.Configuration.GetSection("Maps"));
// Map answers are large and repetitive, so they alone are compressed (MapSwitch.Compressed picks them): Brotli, gzip as the fallback, fastest level.
services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.Providers.Add<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProvider>();
    o.Providers.Add<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProvider>();
});
services.Configure<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProviderOptions>(o => o.Level = System.IO.Compression.CompressionLevel.Fastest);
services.Configure<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProviderOptions>(o => o.Level = System.IO.Compression.CompressionLevel.Fastest);
// The AI assistant (0.15.0): one CMX key (Ai:ApiKey), a monthly ceiling for every organization, and the price table.
services.Configure<FourC.Cmms.Api.Features.Ai.AiOptions>(builder.Configuration.GetSection("Ai"));
services.AddSingleton<FourC.Cmms.Api.Features.Ai.IAiClient, FourC.Cmms.Api.Features.Ai.AnthropicAiClient>();
services.AddScoped<FourC.Cmms.Api.Features.Ai.AiService>();
var emailOptions = builder.Configuration.GetSection("Email").Get<EmailOptions>() ?? new();
if (emailOptions.Available)
{
    if (string.Equals(emailOptions.Provider, "ses", StringComparison.OrdinalIgnoreCase)) services.AddSingleton<IEmailSender, SesEmailSender>();
    else services.AddSingleton<IEmailSender, SmtpEmailSender>();
}
services.AddSingleton<EmailOutbox>();
services.AddScoped<DbContextOptionsFactory>();
services.AddSingleton<EmailSenderService>();
services.AddHostedService(sp => sp.GetRequiredService<EmailSenderService>());
services.AddSingleton<OverdueNotifier>();
services.AddHttpClient("fcm", c => c.Timeout = TimeSpan.FromSeconds(20));
services.AddSingleton<IPushTransport, FcmPushTransport>();
services.AddSingleton<PushOutbox>();
services.AddSingleton<PushSenderService>();
services.AddHostedService(sp => sp.GetRequiredService<PushSenderService>());
services.AddHostedService(sp => sp.GetRequiredService<OverdueNotifier>());
services.AddSingleton<ContractNotifier>();
services.AddHostedService(sp => sp.GetRequiredService<ContractNotifier>());
// Permits to work (0.40.0): every 60 s an Issued permit past its end is suspended and its running work held; a singleton so tests can run it.
services.AddSingleton<FourC.Cmms.Api.Features.Safety.PermitSweep>();
services.AddHostedService(sp => sp.GetRequiredService<FourC.Cmms.Api.Features.Safety.PermitSweep>());
// Qualification reminders and overdue tool notices (0.41.0): every 15 minutes; a singleton so tests can run it.
services.AddSingleton<FourC.Cmms.Api.Features.Qualifications.ReminderNotifier>();
services.AddHostedService(sp => sp.GetRequiredService<FourC.Cmms.Api.Features.Qualifications.ReminderNotifier>());
// Scheduled report e-mails (0.36.0): every 5 minutes, off where e-mail isn't sent automatically (and under tests, which call RunDueAsync);
// a singleton so tests can run it.
services.AddSingleton<FourC.Cmms.Api.Features.Dashboards.AsPerson>();
services.AddSingleton<FourC.Cmms.Api.Features.Dashboards.ReportScheduleWorker>();
services.AddHostedService(sp => sp.GetRequiredService<FourC.Cmms.Api.Features.Dashboards.ReportScheduleWorker>());
// The platform's own daily jobs (0.29.0: unconfirmed sign-ups removed after 7 days); a singleton so tests can run them.
services.AddSingleton<PlatformJobs>();
services.AddHostedService(sp => sp.GetRequiredService<PlatformJobs>());
services.AddExceptionHandler<ApiExceptionHandler>();
services.AddProblemDetails();
services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
});
// The API description declares the key scheme (0.26.0), so the docs' "Try it" takes a key.
services.AddOpenApi(o => o.AddDocumentTransformer((doc, _, _) =>
{
    doc.Components ??= new Microsoft.OpenApi.OpenApiComponents();
    doc.Components.SecuritySchemes ??= new Dictionary<string, Microsoft.OpenApi.IOpenApiSecurityScheme>();
    doc.Components.SecuritySchemes["ApiKey"] = new Microsoft.OpenApi.OpenApiSecurityScheme
    {
        Type = Microsoft.OpenApi.SecuritySchemeType.Http, Scheme = "bearer",
        Description = "An API key from Settings › API keys: \"Authorization: Bearer cmx_…\" (or the X-Api-Key header).",
    };
    doc.Security = [new Microsoft.OpenApi.OpenApiSecurityRequirement { [new Microsoft.OpenApi.OpenApiSecuritySchemeReference("ApiKey", doc)] = [] }];
    return Task.CompletedTask;
}));

var app = builder.Build();

// A map style the page's policy would not let load is a mistake in the deployment: the server refuses to start, with the reason (0.42.0).
if (MapOptions.Problem(app.Configuration["Maps:StyleUrl"], app.Configuration["Maps:Hosts"]) is { } mapsProblem)
    throw new InvalidOperationException(mapsProblem);

// No master key outside development: recovery codes are still keyed, but with a public constant, so the operator hears about it (0.30.0).
if (!app.Services.GetRequiredService<SecurityKeys>().Configured && !app.Environment.IsDevelopment())
    app.Logger.LogWarning("{Setting} is not set, so recovery codes are protected with a fixed key. Set it in production.", SecurityKeys.Setting);

// E-mail confirmation asked for, but nothing can send the link (0.29.0): it stays off, and the operator hears why.
if (SignUpConfirmation.StartupWarning(app.Configuration,
        app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<EmailOptions>>().Value.Available) is { } confirmationWarning)
    app.Logger.LogWarning("{Warning}", confirmationWarning);

if (app.Configuration.GetValue("Database:MigrateOnStartup", true))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<CmmsDbContext>();
    FourC.Cmms.Core.Services.DatabaseSettings.UseMigrationTimeout(db, app.Configuration);
    await db.Database.MigrateAsync();
    if (await FourC.Cmms.Core.Services.DatabaseSettings.EnsureReadCommittedSnapshotAsync(db))
        app.Logger.LogInformation("Turned on READ_COMMITTED_SNAPSHOT: reads no longer wait for other people's unsaved work.");
    await FourC.Cmms.Core.Services.DueBackfill.RunAsync(db);
    // A key ring made before 0.30.0 holds its keys in plain text: with a master key set, an encrypted key becomes the default two days after this start.
    await KeyRingProtection.EnsureEncryptedDefaultKeyAsync(app.Services);
    // 30 days after an encrypted key became the default, the plain keys are revoked (after the stored protected values move to the new key).
    try { await KeyRingProtection.RevokePlainKeysAsync(app.Services, db); }
    catch (Exception e) { app.Logger.LogError("Couldn't retire the plain data-protection keys ({Error}); they stay for now.", e.GetType().Name); }
    // Brands, models and units from the texts records carry (0.21.0): builds the starting lists on upgrade, then a few queries.
    await FourC.Cmms.Core.Services.ReferenceLists.ReconcileAllAsync(db, failed: (tenant, e) =>
        app.Logger.LogError(e, "Couldn't build the brand, model and unit lists for organization {Tenant}; it keeps working without them.", tenant));
}

// The first console operator (0.29.4): Operator:BootstrapEmail gets a setup link while nobody has set up. A failure is logged by type
// (never the address) and the server starts anyway.
try { await OperatorBootstrap.RunAsync(app.Services, DateTimeOffset.UtcNow, CancellationToken.None); }
catch (Exception e) { app.Logger.LogError("Couldn't set up the first console operator ({Error}); the server starts without it.", e.GetType().Name); }

// The app says which language it shows (Accept-Language); messages come back in it. Only the wording changes: numbers
// and dates the server formats keep the invariant culture.
app.UseRequestLocalization(o =>
{
    o.SetDefaultCulture("en");
    o.SupportedCultures = [System.Globalization.CultureInfo.InvariantCulture, new System.Globalization.CultureInfo("en")];
    o.SupportedUICultures = [new System.Globalization.CultureInfo("en"), new System.Globalization.CultureInfo("ar")];
    o.FallBackToParentUICultures = true;
});
app.UseExceptionHandler();
app.UseSecurityHeaders();
app.UseWhen(FourC.Cmms.Api.Features.Maps.MapSwitch.Compressed, b => b.UseResponseCompression());
app.UseOperatorNetworkAllowList(); // before sign-in: outside the allowed networks, /api/operator isn't there (0.29.4)
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider = StaticFileTypes.Provider() });
app.UseAuthentication();
FourC.Cmms.Api.Features.Support.SupportVisitGuard.UseSupportVisitGuard(app); // a tab of another sign-in is refused before anything runs (0.30.1)
app.UseSiteAccess();
app.UseRateLimiter();
app.UseApiKeyRules();
app.UseOrgNetworks(); // office users only from the organization's allowed networks (0.30.0)
app.UseSubscriptionGate();
app.UseAuthorization();

// Signed in or with a key (0.26.0): the description isn't public.
app.MapOpenApi().RequireAuthorization();
// The page starts Scalar with an inline script, which the global policy (script-src 'self') refuses: the page gets the same
// policy plus a nonce made for this response, carried by its script tags. Scalar's default fonts come from scalar.com, which
// font-src 'self' refuses too, so they are off (the page uses the system's fonts).
app.MapScalarApiReference("/api/docs", (ScalarOptions options, HttpContext http) =>
{
    var nonce = SecurityHeaders.NewNonce();
    options.WithNonce(nonce).DisableDefaultFonts();
    http.Response.Headers.ContentSecurityPolicy = SecurityHeaders.ContentSecurityPolicyWithScriptNonce(nonce);
}).RequireAuthorization();

var api = app.MapGroup("/api");
var version = app.Configuration["App:Version"] is { Length: > 0 } v ? v : "dev";
// The release number (VERSION file, stamped into the assembly at build time); "version" stays the commit for deploy checks.
var release = AppRelease.Number;
api.MapGet("/health", () => Results.Ok(new { status = "ok", version, release })).AllowAnonymous();
api.MapAuthEndpoints();
api.MapTwoStepEndpoints();
api.MapPasskeyEndpoints();
api.MapSignInGateEndpoints();
api.MapSiteEndpoints();
api.MapLocationEndpoints();
api.MapAssetEndpoints();
FourC.Cmms.Api.Features.Maps.LinearEndpoints.MapLinearEndpoints(api); // the defects strip of a linear asset (0.42.0)
FourC.Cmms.Api.Features.Maps.MapEndpoints.MapMapEndpoints(api); // the map page's answers: assets, work, permits, nearby (0.42.0)
FourC.Cmms.Api.Features.Maps.TechMapEndpoints.MapTechMapEndpoints(api); // the phone's map answer (0.42.0)
FourC.Cmms.Api.Features.Maps.CheckIns.MapCheckInEndpoints(api); // a work order's check-ins, never a position (0.42.0)
api.MapAssetPartEndpoints();
api.MapAssetCategoryEndpoints();
api.MapCustomFieldEndpoints();
api.MapSpecificationEndpoints();
api.MapNameplateEndpoints();
api.MapAttachmentEndpoints();
api.MapAuditEndpoints();
api.MapAdminEndpoints();
api.MapPeopleEndpoints();
api.MapTeamEndpoints();
api.MapImportEndpoints();
api.MapOrganizationExportEndpoints();
api.MapWorkRequestEndpoints();
api.MapRequestTypeEndpoints();
api.MapRequestFeedbackEndpoints();
api.MapStockCountEndpoints();
api.MapWorkOrderEndpoints();
api.MapCodeEndpoints();
FourC.Cmms.Api.Features.CodeQuality.CodeHistory.Map(api);
FourC.Cmms.Api.Features.CodeQuality.CodeCheckEndpoints.Map(api);
FourC.Cmms.Api.Features.Fmea.FmeaEndpoints.Map(api);
FourC.Cmms.Api.Features.Fmea.PmReview.Map(api);
FourC.Cmms.Api.Features.Safety.SafetyLibraryEndpoints.Map(api); // hazards, permit types and isolation points (0.40.0)
FourC.Cmms.Api.Features.Qualifications.QualificationEndpoints.Map(api); // qualifications, people's records and crew types (0.41.0)
FourC.Cmms.Api.Features.Safety.SafetyPlanEndpoints.Map(api); // safety plans of templates and assets, and a work order's own (0.40.0)
FourC.Cmms.Api.Features.Safety.PermitEndpoints.Map(api); // permits to work: request, approve, issue, suspend, close, cancel and gas tests (0.40.0)
FourC.Cmms.Api.Features.Safety.PermitBoard.Map(api); // the permit board: live permits by site and area, with conflicts (0.40.0)
FourC.Cmms.Api.Features.Safety.SafetySuggest.Map(api); // AI suggestions of hazards, permit types and isolation points; a person ticks them (0.40.0)
api.MapDowntimeEndpoints();
api.MapHealthAdminEndpoints();
api.MapCriticalityEndpoints();
api.MapAssetLinkEndpoints();
api.MapAssetHealthReadEndpoints();
api.MapHealthSettingsEndpoints();
api.MapPlanningEndpoints();
api.MapPlanningBoardEndpoints();
api.MapAvailabilityEndpoints();
api.MapTimesheetEndpoints();
api.MapCostCentreEndpoints();
api.MapBudgetEndpoints();
api.MapBrandEndpoints();
api.MapUnitEndpoints();
api.MapSecurityEndpoints();
api.MapAccessReviewEndpoints();
api.MapTrustEndpoints();
app.MapSecurityTxt(); // /.well-known/security.txt, only while a contact is set (0.30.0)
api.MapActivityEndpoints();
api.MapAnonymiseEndpoints();
api.MapStorageEndpoints();
api.MapServiceAccountEndpoints();
api.MapApiKeyEndpoints();
api.MapAssetGroupEndpoints();
api.MapPmEndpoints();
api.MapPmCalendarEndpoints();
api.MapMeasurementPointEndpoints();
api.MapWorkGroupEndpoints();
api.MapAssetChecklistEndpoints();
api.MapInventoryEndpoints();
api.MapStockOptimisationReadEndpoints();
api.MapStockSettingsEndpoints();
api.MapStockLevelChangeEndpoints();
api.MapKitEndpoints();
api.MapCycleCountEndpoints();
api.MapPickListEndpoints();
api.MapShipmentEndpoints();
api.MapPurchasingEndpoints();
api.MapSerialUnitEndpoints();
FourC.Cmms.Api.Features.Tools.ToolEndpoints.Map(api); // tool checkout, return, lost and the tool list (0.41.0)
api.MapPurchaseRequestEndpoints();
api.MapContractorEndpoints();
api.MapContractEndpoints();
api.MapCatalogueEndpoints();
api.MapApprovalLevelEndpoints();
api.MapMyApprovalsEndpoints();
api.MapReportEndpoints();
FourC.Cmms.Api.Features.Dashboards.SavedReportEndpoints.MapSavedReportEndpoints(api);
FourC.Cmms.Api.Features.Dashboards.BulletinEndpoints.MapBulletinEndpoints(api);
FourC.Cmms.Api.Features.Dashboards.DashboardBoardEndpoints.MapDashboardBoardEndpoints(api);
FourC.Cmms.Api.Features.Dashboards.KpiEndpoints.MapKpiEndpoints(api);
FourC.Cmms.Api.Features.Dashboards.FeedEndpoints.MapFeedEndpoints(api);
FourC.Cmms.Api.Features.Dashboards.ReportScheduleEndpoints.MapReportScheduleEndpoints(api);
api.MapDashboardEndpoints();
api.MapAlertEndpoints();
api.MapEmailEndpoints();
api.MapViewEndpoints();
api.MapDeviceEndpoints();
api.MapTechEndpoints();
FourC.Cmms.Api.Features.Ai.AiEndpoints.MapAiEndpoints(api);
api.MapTechActions();
api.MapLabelEndpoints();
api.MapPrintLayoutEndpoints();
// The client console (0.29.4): one group, /api/operator, that every console feature maps onto. It needs a console session unless an
// endpoint opens itself, and takes changes only from the console's own page.
var console = api.MapConsole();
console.MapConsoleOperatorEndpoints();
console.MapConsoleClientEndpoints();
console.MapLegacyImportEndpoints();
console.MapConsoleExcelEndpoints();

app.MapFallbackToFile("index.html");
app.Run();

public partial class Program;
