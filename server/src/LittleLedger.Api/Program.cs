using LittleLedger.Api;
using LittleLedger.Api.Features.Accounts;
using LittleLedger.Api.Features.Audit;
using LittleLedger.Api.Features.Backups;
using LittleLedger.Api.Features.Banking;
using LittleLedger.Api.Features.Withholdings;
using LittleLedger.Api.Features.Periods;
using LittleLedger.Api.Features.Reports;
using LittleLedger.Api.Features.Attachments;
using LittleLedger.Api.Features.Licensing;
using LittleLedger.Api.Features.Journal;
using LittleLedger.Api.Features.QuickEntries;
using LittleLedger.Api.Features.Partners;
using LittleLedger.Api.Features.Receivables;
using LittleLedger.Api.Features.Trial;
using LittleLedger.Api.Realtime;
using LittleLedger.Api.Features.TaxParams;
using LittleLedger.Api.Features.Auth;
using LittleLedger.Api.Features.Setup;
using LittleLedger.Data.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using LittleLedger.Api.Features.Companies;
using LittleLedger.Api.Features.Roles;
using LittleLedger.Api.Features.Users;
using LittleLedger.Api.Infrastructure;
using LittleLedger.Api.Security;
using LittleLedger.Api.Sidecar;
using LittleLedger.Data;
using LittleLedger.Data.SystemDb;

// QuestPDF Community licence (free under US$1M annual revenue); see docs/00-decisions.md.
QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
// Reports use the operating system's Traditional Chinese font (ReportPdf.Fonts); QuestPDF 2026.9 turned this off by default.
QuestPDF.Settings.UseSystemFonts = true;

var builder = WebApplication.CreateBuilder(args);
builder.AddSidecar(args);

builder.Services.AddSingleton(sp =>
    sp.GetRequiredService<IConfiguration>().GetSection(StorageOptions.Section).Get<StorageOptions>() ?? new StorageOptions());
builder.Services.AddSystemDb();
builder.Services.AddSingleton<ILicenseTrust, ProductionLicenseTrust>();
builder.Services.AddSingleton<LicenseAuditQueue>();
builder.Services.AddSingleton<LicenseService>();
builder.Services.AddSingleton<IEditionProvider>(sp => sp.GetRequiredService<LicenseService>());
builder.Services.AddHostedService<LicenseAuditWriter>();
builder.Services.AddSingleton<IPasswordHasher, Argon2idPasswordHasher>();
builder.Services.ConfigureHttpJsonOptions(o => JsonSetup.Configure(o.SerializerOptions));
builder.Services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);
builder.Services.AddProblemDetails();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<FieldProtector>();
builder.Services.AddScoped<SessionService>();
builder.Services.AddScoped<PermissionService>();
builder.Services.AddScoped<BackupService>();
builder.Services.AddScoped<TaxParamService>();
builder.Services.AddSignalR().AddJsonProtocol(o => JsonSetup.Configure(o.PayloadSerializerOptions));
builder.Services.AddSingleton<Notifier>();
builder.Services.AddSingleton<ITaxParamTrust, ProductionTaxParamTrust>();
builder.Services.AddHostedService<ScheduledBackupService>();
builder.Services.AddAuthentication(BearerAuthenticationHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, BearerAuthenticationHandler>(BearerAuthenticationHandler.SchemeName, null);
// Every endpoint requires a signed-in user unless it opts out with AllowAnonymous.
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

var app = builder.Build();

await app.Services.MigrateSystemDbAsync();
await using (var scope = app.Services.CreateAsyncScope())
    await scope.ServiceProvider.GetRequiredService<TaxParamService>().EnsureBuiltInAsync();

app.UseExceptionHandler(new ExceptionHandlerOptions { ExceptionHandler = ApiErrors.HandleAsync });
app.UseSidecar();
app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<PasswordChangeGate>();
app.MapHealthEndpoints();
app.MapSetupEndpoints();
app.MapAuthEndpoints();
app.MapCompanyEndpoints();
app.MapUserEndpoints();
app.MapRoleEndpoints();
app.MapAuditEndpoints();
app.MapAccountEndpoints();
app.MapBackupEndpoints();
app.MapTaxParamEndpoints();
app.MapJournalEntryEndpoints();
app.MapJournalTemplateEndpoints();
app.MapQuickEntryEndpoints();
app.MapPartnerEndpoints();
app.MapReceiptEndpoints();
app.MapBankEndpoints();
app.MapWithholdingEndpoints();
app.MapPeriodEndpoints();
app.MapReportEndpoints();
app.MapDashboardEndpoints();
app.MapAttachmentEndpoints();
app.MapLicenseEndpoints();
app.MapTrialEndpoints();
app.MapHub<NotifyHub>(NotifyHub.Path);

app.Run();

/// <summary>Exposed so integration tests can host the API with WebApplicationFactory.</summary>
public partial class Program;
