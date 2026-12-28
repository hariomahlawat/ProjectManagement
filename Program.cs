using DocumentFormat.OpenXml.Office2016.Drawing.ChartDrawing;
using Ganss.Xss;
using Markdig;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.AspNetCore.Server.IIS;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Npgsql;
using ProjectManagement.Application.Ffc;
using ProjectManagement.Application.Ipr;
using ProjectManagement.Application.Security;
using ProjectManagement.Areas.ProjectOfficeReports.Application;
using ProjectManagement.Areas.ProjectOfficeReports.Domain;
using ProjectManagement.Areas.ProjectOfficeReports.Proliferation.ViewModels;
using ProjectManagement.Configuration;
using ProjectManagement.Contracts;
using ProjectManagement.Contracts.Activities;
using ProjectManagement.Contracts.Stages;
using ProjectManagement.Data;
using ProjectManagement.Features.MediaLibrary;
using ProjectManagement.Features.MediaLibrary.Data;
using ProjectManagement.Features.MediaLibrary.Outbox;
using ProjectManagement.Features.MediaLibrary.Services;
using ProjectManagement.Features.PhotoTools;
using ProjectManagement.Features.Collage;
using ProjectManagement.Features.Notifications;
using ProjectManagement.Features.Chat;
using ProjectManagement.Services.Chat;
using ProjectManagement.Features.Remarks;
using ProjectManagement.Features.Users;
using ProjectManagement.Helpers;
using ProjectManagement.Services.Compendiums;
using ProjectManagement.Hosted;
using ProjectManagement.Hubs;
using ProjectManagement.Services.Approvals;
using ProjectManagement.Infrastructure;
using ProjectManagement.Infrastructure.Usage;
using ProjectManagement.Infrastructure.Activities;
using ProjectManagement.Models;
using ProjectManagement.Models.Stages;
using ProjectManagement.Services;
using ProjectManagement.Services.Calendar;
using ProjectManagement.Services.Activities;
using ProjectManagement.Services.Analytics;
using ProjectManagement.Services.ActionTasks;
using ProjectManagement.Services.Admin;
using ProjectManagement.Services.Admin.AccessGovernance;
using ProjectManagement.Services.Admin.Calendar;
using ProjectManagement.Services.Admin.Ingestion;
using ProjectManagement.Services.Admin.MasterData;
using ProjectManagement.Services.Admin.MasterData.Integrity;
using ProjectManagement.Services.Admin.Maintenance;
using ProjectManagement.Services.Admin.Recovery;
using ProjectManagement.Services.Dashboard;
using ProjectManagement.Services.DocRepo;
using ProjectManagement.Services.Documents;
using ProjectManagement.Services.Ffc;
using ProjectManagement.Services.Ffc.Exports;
using ProjectManagement.Services.Ffc.Presentation;
using ProjectManagement.Services.IndustryPartners;
using ProjectManagement.Services.Navigation;
using ProjectManagement.Services.Notifications;
using ProjectManagement.Services.Notebook;
using ProjectManagement.Services.Search;
using ProjectManagement.Services.SearchV2;
using ProjectManagement.Services.Ocr;
using ProjectManagement.Services.Plans;
using ProjectManagement.Services.ProjectOfficeReports.Training;
using ProjectManagement.Services.Projects;
using ProjectManagement.Services.Arpp;
using ProjectManagement.Services.ProjectBriefings;
using ProjectManagement.Services.ProjectBriefings.Presentation;
using ProjectManagement.Services.Publications;
using ProjectManagement.Services.Remarks;
using ProjectManagement.Services.Reports.ProgressReview;
using ProjectManagement.Services.Reports.ArppFyProjectUpdate;
using ProjectManagement.Services.Scheduling;
using ProjectManagement.Services.Stages;
using ProjectManagement.Services.Text;
using ProjectManagement.Services.Startup;
using ProjectManagement.Services.Security;
using ProjectManagement.Services.Storage;
using ProjectManagement.Services.Usage;
using ProjectManagement.Utilities;
using ProjectManagement.Utilities.Reporting;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.RateLimiting;


Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

var runForecastBackfill = args.Any(a => string.Equals(a, "--backfill-forecast", StringComparison.OrdinalIgnoreCase));

if (args.Any(a => string.Equals(
        a,
        CompendiumOfflineSelfTest.CommandLineSwitch,
        StringComparison.OrdinalIgnoreCase)))
{
    // Run before host/configuration/database construction so an air-gapped IIS payload can
    // validate its local PDF native dependencies and bundled fonts in complete isolation.
    Environment.ExitCode = CompendiumOfflineSelfTest.Run();
    return;
}

var builder = WebApplication.CreateBuilder(args);

builder.Logging.AddConsole();
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Model.Validation", LogLevel.Warning);
builder.Logging.AddFilter("ProjectManagement.Services.TodoService", LogLevel.None);
builder.Logging.AddFilter("ProjectManagement.Services.TodoPurgeWorker", LogLevel.Warning);

builder.Services.AddDataProtection()
    .SetApplicationName("ProjectManagement_SDD");
builder.Services.AddOptions<KeyManagementOptions>()
    .Configure<IConfiguration, ILoggerFactory>((options, configuration, loggerFactory) =>
    {
        // Resolve after host configuration is composed, including per-test overrides.
        // The default configuration providers still include the DP_KEYS_DIR environment variable.
        var keysDir = configuration["DP_KEYS_DIR"];
        if (string.IsNullOrWhiteSpace(keysDir))
        {
            // Preserve deployed key locations so existing cookies remain readable.
            keysDir = builder.Environment.IsDevelopment()
                ? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "PRISM-ERP",
                    "DataProtectionKeys")
                : "/var/pm/keys";
        }

        Directory.CreateDirectory(keysDir);
        options.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(keysDir), loggerFactory);
    })
    .ValidateOnStart();

builder.Services.AddMetrics();

builder.Services.AddSignalR(options =>
{
    // Tolerate short workstation sleep, tab suspension and transient proxy pauses without
    // prematurely abandoning an otherwise healthy authenticated notification connection.
    options.KeepAliveInterval = TimeSpan.FromSeconds(15);
    options.ClientTimeoutInterval = TimeSpan.FromSeconds(90);
    options.HandshakeTimeout = TimeSpan.FromSeconds(15);
    options.EnableDetailedErrors = builder.Environment.IsDevelopment();
});

builder.Services.AddScoped<IsoCountrySeeder>();

// ---------- Database (PostgreSQL) ----------
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
{
    connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")
        ?? Environment.GetEnvironmentVariable("DefaultConnection")
        ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");
}

var csb = new NpgsqlConnectionStringBuilder(connectionString);

builder.Services.AddSingleton<PrismMediaOutboxSaveChangesInterceptor>();
builder.Services.AddDbContext<ApplicationDbContext>((serviceProvider, options) =>
    options
        .UseNpgsql(csb.ConnectionString)
        .AddInterceptors(serviceProvider.GetRequiredService<PrismMediaOutboxSaveChangesInterceptor>()));

// ---------- Enterprise media library (PRISM + optional local/UNC folders) ----------
builder.Services.AddMediaLibrary(builder.Configuration, csb.ConnectionString);

// ---------- Photo Tools: Remove background on the server (off until a model is installed) ----------
builder.Services.AddPhotoTools(builder.Configuration);
builder.Services.AddCollage();

builder.Services.AddDatabaseDeveloperPageExceptionFilter();

// Optional: smooth over DateTime quirks if you use legacy semantics
AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
AppContext.SetSwitch("Npgsql.DisableDateTimeInfinityConversions", true);

// ---------- Identity (username/password without email confirmation) ----------
builder.Services
    .AddIdentity<ApplicationUser, IdentityRole>(o =>
    {
        o.SignIn.RequireConfirmedAccount = false;
        o.User.RequireUniqueEmail = false;
        o.Password.RequireDigit = false;
        o.Password.RequireNonAlphanumeric = false;
        o.Password.RequireUppercase = false;
        o.Password.RequireLowercase = true;
        o.Password.RequiredLength = 8;
        o.Lockout.MaxFailedAccessAttempts = 5;
    })
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddDefaultTokenProviders();

// Re-check signed-in users against their security stamp every minute (default) instead of
// Identity's 30, so disabling, resetting or demoting an account takes effect promptly.
builder.Services.AddOptions<SecurityStampValidatorOptions>()
    .Configure<IConfiguration>(SessionRevalidation.Configure);

builder.Services.AddAuthorization(options =>
{
    // SECTION: Administrative capability policies
    // The authoritative catalogue also drives Access Governance, navigation and tests.
    AdminCapabilityCatalog.RegisterPolicies(options);
    options.AddPolicy(Policies.Usage.View, policy =>
        policy.RequireRole(Policies.Usage.ViewerRoles));
    options.AddPolicy(Policies.Projects.Create, policy =>
        policy.RequireRole(Policies.Projects.CreatorRoles));

    // SECTION: Calendar authorization policies
    options.AddPolicy(Policies.Calendar.ManageEvents, policy =>
        policy.RequireRole(Policies.Calendar.EventManagerRoles));
    options.AddPolicy(Policies.Calendar.ManageCelebrations, policy =>
        policy.RequireRole(Policies.Calendar.CelebrationManagerRoles));
    options.AddPolicy(Policies.Calendar.ManageBirthdays, policy =>
        policy.RequireRole(Policies.Calendar.BirthdayManagerRoles));
    options.AddPolicy(Policies.Calendar.ManageAnniversaries, policy =>
        policy.RequireRole(Policies.Calendar.AnniversaryManagerRoles));
    options.AddPolicy(Policies.Checklist.View, policy =>
        policy.RequireAuthenticatedUser());
    options.AddPolicy(Policies.Checklist.Edit, policy =>
        policy.RequireRole(Policies.Checklist.EditorRoles));
    options.AddPolicy(Policies.Checklist.EditPurpose, policy =>
        policy.RequireRole(Policies.Checklist.PurposeEditorRoles));
    options.AddPolicy(ProjectOfficeReportsPolicies.ManageFfc, policy =>
        policy.RequireFfcManager());
    options.AddPolicy(ProjectOfficeReportsPolicies.InlineEditFfc, policy =>
        policy.RequireFfcInlineEditor());
    options.AddPolicy(ProjectOfficeReportsPolicies.ViewVisits, policy =>
        policy.RequireAuthenticatedUser());
    options.AddPolicy(ProjectOfficeReportsPolicies.ManageVisits, policy =>
        policy.RequireProjectOfficeManager());
    options.AddPolicy(ProjectOfficeReportsPolicies.ManageSocialMediaEvents, policy =>
        policy.RequireProjectOfficeManager());
    options.AddPolicy(ProjectOfficeReportsPolicies.ViewTotTracker, policy =>
        policy.RequireTotTrackerViewer());
    options.AddPolicy(ProjectOfficeReportsPolicies.ManageTotTracker, policy =>
        policy.RequireTotTrackerSubmitter());
    options.AddPolicy(ProjectOfficeReportsPolicies.ApproveTotTracker, policy =>
        policy.RequireTotTrackerApprover());
    options.AddPolicy(ProjectOfficeReportsPolicies.ViewTrainingTracker, policy =>
        policy.RequireTrainingTrackerViewer());
    options.AddPolicy(ProjectOfficeReportsPolicies.ManageTrainingTracker, policy =>
        policy.RequireTrainingTrackerManager());
    options.AddPolicy(ProjectOfficeReportsPolicies.ApproveTrainingTracker, policy =>
        policy.RequireTrainingTrackerApprover());
    options.AddPolicy(ProjectOfficeReportsPolicies.ViewProgressReview, policy =>
        policy.RequireProgressReviewViewer());
    options.AddPolicy(ProjectOfficeReportsPolicies.ViewProliferationTracker, policy =>
        policy.RequireProliferationViewer());
    options.AddPolicy(ProjectOfficeReportsPolicies.SubmitProliferationTracker, policy =>
        policy.RequireProliferationSubmitter());
    options.AddPolicy(ProjectOfficeReportsPolicies.ApproveProliferationTracker, policy =>
        policy.RequireProliferationApprover());
    options.AddPolicy(ProjectOfficeReportsPolicies.ManageProliferationPreferences, policy =>
        policy.RequireProliferationPreferenceManager());
    options.AddPolicy(ProjectOfficeReportsPolicies.ViewArpp, policy =>
        policy.RequireArppViewer());
    options.AddPolicy(ProjectOfficeReportsPolicies.ManageArpp, policy =>
        policy.RequireArppManager());
    options.AddPolicy(ProjectOfficeReportsPolicies.VerifyArpp, policy =>
        policy.RequireArppVerifier());
    options.AddPolicy(ProjectOfficeReportsPolicies.UnlockArpp, policy =>
        policy.RequireArppUnlocker());
    options.AddPolicy(Policies.Ipr.View, policy =>
        policy.RequireAuthenticatedUser());
    options.AddPolicy(Policies.Ipr.Edit, policy =>
        policy.RequireRole(Policies.Ipr.EditAllowedRoles));
    // SECTION: IT projects authorization policies (docs/ux/it-projects.md)
    options.AddPolicy(Policies.ItProjects.View, policy =>
        policy.RequireAuthenticatedUser());
    options.AddPolicy(Policies.ItProjects.Manage, policy =>
        policy.RequireRole(Policies.ItProjects.ManageRoles));
    options.AddPolicy(Policies.ItProjects.Remark, policy =>
        policy.RequireRole(Policies.ItProjects.RemarkRoles));
    // MOLTI projects and SRE projects (docs/ux/molti-sre-projects.md). The assigned Project
    // Officer's rights on a project are a per-project check in ItProjectAccess.
    options.AddPolicy(Policies.MoltiProjects.View, policy =>
        policy.RequireAuthenticatedUser());
    options.AddPolicy(Policies.MoltiProjects.Manage, policy =>
        policy.RequireRole(Policies.MoltiProjects.ManageRoles));
    options.AddPolicy(Policies.MoltiProjects.Remark, policy =>
        policy.RequireRole(Policies.MoltiProjects.RemarkRoles));
    options.AddPolicy(Policies.SreProjects.View, policy =>
        policy.RequireAuthenticatedUser());
    options.AddPolicy(Policies.SreProjects.Manage, policy =>
        policy.RequireRole(Policies.SreProjects.ManageRoles));
    options.AddPolicy(Policies.SreProjects.Remark, policy =>
        policy.RequireRole(Policies.SreProjects.RemarkRoles));
    // SECTION: Industry partner authorization policies
    // NOTE: The Industry Partners page is available to every authenticated user.
    options.AddPolicy(Policies.IndustryPartners.View, policy =>
        policy.RequireAuthenticatedUser());
    options.AddPolicy(Policies.IndustryPartners.Create, policy =>
        policy.RequireRole(Policies.IndustryPartners.CreateAllowedRoles));
    options.AddPolicy(Policies.IndustryPartners.EditAny, policy =>
        policy.RequireRole(Policies.IndustryPartners.EditAnyAllowedRoles));
    options.AddPolicy(Policies.IndustryPartners.Delete, policy =>
        policy.RequireRole(Policies.IndustryPartners.DeleteAllowedRoles));
    options.AddPolicy(Policies.IndustryPartners.AddContact, policy =>
        policy.RequireAuthenticatedUser());
    options.AddPolicy(Policies.IndustryPartners.ManageAnyContact, policy =>
        policy.RequireRole(Policies.IndustryPartners.ContactOverrideRoles));
    options.AddPolicy(Policies.Documents.View, policy =>
        policy.RequireAuthenticatedUser());

    options.AddPolicy(Policies.Documents.Upload, policy =>
        policy.RequireRole(Policies.Documents.UploadAndSoftDeleteRoles));
    options.AddPolicy(Policies.Documents.SoftDelete, policy =>
        policy.RequireRole(Policies.Documents.UploadAndSoftDeleteRoles));
    options.AddPolicy(Policies.Documents.ManageCategories, policy =>
        policy.RequireRole(Policies.Documents.CategoryManagerRoles));
    options.AddPolicy(Policies.Documents.DeleteApprove, policy =>
        policy.RequireRole(Policies.Documents.DeleteApprovalRoles));
    options.AddPolicy(Policies.Documents.EditMetadata, policy =>
        policy.RequireRole(Policies.Documents.MetadataEditorRoles));
    options.AddPolicy(Policies.Documents.Purge, policy =>
        policy.RequireRole(Policies.Documents.PurgeRoles));
    options.AddPolicy(Policies.Documents.ViewInactive, policy =>
        policy.RequireRole(Policies.Documents.InactiveViewerRoles));

    // SECTION: Action tracker authorization policy
    options.AddPolicy(Policies.ActionTracker.Access, policy =>
        policy.RequireRole(Policies.ActionTracker.AccessAllowedRoles));

    // SECTION: Project briefing deck authorization policy
    options.AddPolicy(Policies.ProjectBriefingDecks.Manage, policy =>
        policy.RequireRole(Policies.ProjectBriefingDecks.ManageAllowedRoles));

    // SECTION: Conference review authorization policy
    options.AddPolicy(Policies.ConferenceRemarks.Manage, policy =>
        policy.RequireRole(Policies.ConferenceRemarks.ManageAllowedRoles));


});

builder.Services.AddAntiforgery(options =>
{
    // SECTION: App-specific antiforgery cookie prevents collisions with other localhost apps.
    options.HeaderName = "X-CSRF-TOKEN";
    options.Cookie.Name = builder.Environment.IsDevelopment()
        ? "PMAntiforgery"
        : "__Host-PMAntiforgery";
    options.Cookie.Path = "/";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
    options.Cookie.SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Strict;
});

builder.Services.ConfigureApplicationCookie(options =>
{
    // SECTION: Environment-aware authentication cookie and API redirect behaviour.
    options.LoginPath = "/Identity/Account/Login";
    options.AccessDeniedPath = "/Identity/Account/AccessDenied";
    options.Cookie.Name = builder.Environment.IsDevelopment()
        ? "PMAuth"
        : "__Host-PMAuth";
    options.Cookie.Path = "/";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
    options.Cookie.SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Strict;
    options.ExpireTimeSpan = TimeSpan.FromMinutes(60);
    options.SlidingExpiration = true;

    options.Events.OnRedirectToLogin = context =>
    {
        if (IsApiOrRealtimeRequest(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        }

        context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    };

    options.Events.OnRedirectToAccessDenied = context =>
    {
        if (IsApiOrRealtimeRequest(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }

        context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    };
});

builder.Services.Configure<LoginRateLimitOptions>(builder.Configuration.GetSection(LoginRateLimitOptions.SectionName));
builder.Services.Configure<DocumentUploadRateLimitOptions>(builder.Configuration.GetSection(DocumentUploadRateLimitOptions.SectionName));
builder.Services.AddSingleton<SharedRateLimiters>();

builder.Services.AddRateLimiter(options =>
{
    // Sign-in attempts are throttled per client address, then against a server-wide allowance
    // (SharedRateLimiters); opening the login page is not throttled.
    options.AddPolicy(LoginRateLimiting.PolicyName, context =>
        LoginRateLimiting.GetPartition(
            context,
            context.RequestServices.GetRequiredService<IOptions<LoginRateLimitOptions>>().Value,
            context.RequestServices.GetRequiredService<SharedRateLimiters>().Login));

    options.OnRejected = (context, _) =>
    {
        if (LoginRateLimiting.IsLoginRequest(context.HttpContext))
        {
            context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger("ProjectManagement.LoginRateLimit")
                .LogWarning("Sign-in attempts throttled (client {ClientIp}).", LoginRateLimiting.ClientLabel(context.HttpContext));
            context.HttpContext.Response.Redirect(LoginRateLimiting.BuildThrottledRedirect(context.HttpContext));
        }
        else if (DocumentUploadRateLimiting.IsUploadRequest(context.HttpContext))
        {
            context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger("ProjectManagement.DocumentUploadRateLimit")
                .LogWarning("Document uploads throttled for {Uploader}.", DocumentUploadRateLimiting.UploaderLabel(context.HttpContext));
            context.HttpContext.Response.Redirect(DocumentUploadRateLimiting.BuildThrottledRedirect(context.HttpContext));
        }
        else if (ChatApi.IsChatRequest(context.HttpContext))
        {
            context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        }

        return ValueTask.CompletedTask;
    };

    // Chat sends are throttled per signed-in user so one stuck client cannot flood a colleague.
    options.AddPolicy(ChatApi.SendRateLimitPolicy, context =>
        ChatApi.GetSendPartition(
            context,
            context.RequestServices.GetRequiredService<IOptionsMonitor<ChatOptions>>().CurrentValue));

    // Status messages, unsends and group changes are pushed to many people; searches scan text.
    options.AddPolicy(ChatApi.ChangeRateLimitPolicy, context =>
        ChatApi.GetChangePartition(
            context,
            context.RequestServices.GetRequiredService<IOptionsMonitor<ChatOptions>>().CurrentValue));
    options.AddPolicy(ChatApi.SearchRateLimitPolicy, context =>
        ChatApi.GetSearchPartition(
            context,
            context.RequestServices.GetRequiredService<IOptionsMonitor<ChatOptions>>().CurrentValue));
    options.AddPolicy(ChatApi.PreviewRateLimitPolicy, context =>
        ChatApi.GetPreviewPartition(
            context,
            context.RequestServices.GetRequiredService<IOptionsMonitor<ChatOptions>>().CurrentValue));
    options.AddPolicy(ChatApi.UploadRateLimitPolicy, context =>
        ChatApi.GetUploadPartition(
            context,
            context.RequestServices.GetRequiredService<IOptionsMonitor<ChatOptions>>().CurrentValue));

    // Document uploads are throttled per signed-in user; opening the upload page is not.
    options.AddPolicy(DocumentUploadRateLimiting.PolicyName, context =>
        DocumentUploadRateLimiting.GetPartition(
            context,
            context.RequestServices.GetRequiredService<IOptions<DocumentUploadRateLimitOptions>>().Value,
            context.RequestServices.GetRequiredService<SharedRateLimiters>().DocumentUpload));
});

builder.Services.AddHsts(o =>
{
    o.Preload = true;
    o.IncludeSubDomains = true;
    o.MaxAge = TimeSpan.FromDays(365);
});

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownNetworks.Clear();
    o.KnownProxies.Clear();
});

builder.Services.AddScoped<IUserManagementService, UserManagementService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddMemoryCache();
builder.Services.AddScoped<IAuditService, AuditService>();
builder.Services.AddScoped<IUserContext, HttpUserContext>();
builder.Services.AddScoped<IActivityRepository, ActivityRepository>();
// SECTION: Doc repository options
builder.Services
    .AddOptions<DocRepoOptions>()
    .Bind(builder.Configuration.GetSection("DocRepo"))
    .ValidateDataAnnotations()
    .Validate(
        options => !options.EnableOcrWorker || !string.IsNullOrWhiteSpace(options.OcrWorkRoot),
        "DocRepo:OcrWorkRoot must be configured when OCR worker is enabled.")
    .Validate(
        options => options.TrashRetentionDays == 0 || options.TrashRetentionDays >= 7,
        "DocRepo:TrashRetentionDays must be 0 (off) or at least 7.")
    .ValidateOnStart();
builder.Services.AddSingleton<IDocStorage, LocalDocStorageService>();
builder.Services.AddSingleton<IDocRepoCoverService, DocRepoCoverService>();
builder.Services.AddScoped<DocRepoTrashPurgeService>();
builder.Services.AddScoped<DocRepoTrashService>();
builder.Services.AddScoped<DocRepoRestoredHiddenService>();
builder.Services.AddScoped<IDocRepoListService, DocRepoListService>();
builder.Services.AddScoped<IDocRepoMissingFilesService, DocRepoMissingFilesService>();
builder.Services.AddHostedService<DocRepoTrashPurgeWorker>();
builder.Services.AddSingleton<IUrlBuilder, UrlBuilder>();
builder.Services.AddScoped<IDocumentOcrService, DocumentOcrService>();
builder.Services.AddScoped<IOcrFailureQueryService, OcrFailureQueryService>();
builder.Services.AddSingleton<IOcrmypdfInvoker, ProcessOcrmypdfInvoker>();
builder.Services.AddSingleton<IPdfTextExtractor, PdfPigTextExtractor>();
builder.Services.AddScoped<OcrmypdfSharedRunner>();
builder.Services.AddScoped<IDocRepoAuditService, DocRepoAuditService>();
builder.Services.AddScoped<IDocRepoAccess, DocRepoAccess>();
builder.Services.AddScoped<DocRepoOcrQueue>();
builder.Services.AddScoped<DocRepoFullTextCatchUp>();
builder.Services.AddScoped<IFileScanner, NoopFileScanner>();
builder.Services.AddScoped<IDocumentOcrRunner, OcrmypdfDocumentOcrRunner>();
builder.Services.AddScoped<IDocumentSearchService, DocumentSearchService>();
builder.Services.AddScoped<IAotsUnreadService, AotsUnreadService>();
builder.Services.AddScoped<IDocRepoIngestionService, DocRepoIngestionService>();
builder.Services.AddScoped<IGlobalDocRepoSearchService, GlobalDocRepoSearchService>();
builder.Services.AddScoped<IGlobalFfcSearchService, GlobalFfcSearchService>();
builder.Services.AddScoped<IGlobalIprSearchService, GlobalIprSearchService>();
builder.Services.AddScoped<IGlobalActivitiesSearchService, GlobalActivitiesSearchService>();
builder.Services.AddScoped<IGlobalItProjectSearchService, GlobalItProjectSearchService>();
builder.Services.AddScoped<IGlobalProjectSearchService, GlobalProjectSearchService>();
builder.Services.AddScoped<IGlobalProjectReportsSearchService, GlobalProjectReportsSearchService>();
// SECTION: Project document OCR option binding
builder.Services
    .AddOptions<ProjectDocumentOcrOptions>()
    .Bind(builder.Configuration.GetSection("ProjectDocuments:Ocr"))
    .ValidateDataAnnotations()
    .Validate(
        options => !string.IsNullOrWhiteSpace(options.WorkRoot),
        "ProjectDocuments:Ocr:WorkRoot must be configured.")
    .ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<ProjectDocumentOcrOptions>, ProjectDocumentOcrOptionsValidator>();
builder.Services.AddSingleton<IProjectDocumentStorageResolver, ProjectDocumentStorageResolver>();
// SECTION: Project document text extraction option binding
builder.Services
    .AddOptions<ProjectDocumentTextExtractorOptions>()
    .Bind(builder.Configuration.GetSection("ProjectDocuments:TextExtraction"))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<ProjectDocumentTextExtractorOptions>, ProjectDocumentTextExtractorOptionsValidator>();
builder.Services.AddScoped<IProjectDocumentTextExtractor, ProjectDocumentTextExtractor>();
builder.Services.AddScoped<IProjectDocumentOcrRunner, OcrmypdfProjectOcrRunner>();
builder.Services.AddScoped<IGlobalProjectDocumentSearchService, GlobalProjectDocumentSearchService>();
builder.Services.AddScoped<IGlobalSearchService, GlobalSearchService>();
builder.Services.AddSearchV2(builder.Configuration);

builder.Services
    .AddOptions<OcrBackfillOptions>()
    .Bind(builder.Configuration.GetSection("OcrBackfill"))
    .ValidateOnStart();
builder.Services.AddScoped<OcrTextBackfillService>();

if (builder.Configuration.GetValue("DocRepo:EnableOcrWorker", true))
{
    builder.Services.AddHostedService<DocRepoOcrWorker>();
}

if (builder.Configuration.GetValue("ProjectDocuments:Ocr:EnableWorker", true))
{
    builder.Services.AddHostedService<ProjectDocumentOcrWorker>();
}

if (builder.Configuration.GetValue("OcrBackfill:Enabled", false))
{
    builder.Services.AddHostedService<OcrTextBackfillWorker>();
}

builder.Services.AddScoped<IActivityTypeRepository, ActivityTypeRepository>();
builder.Services.AddScoped<IActivityInputValidator, ActivityInputValidator>();
builder.Services.AddScoped<IActivityTypeValidator, ActivityTypeValidator>();
builder.Services.AddScoped<IActivityAttachmentValidator, ActivityAttachmentValidator>();
builder.Services.AddScoped<IActivityAttachmentStorage, FileSystemActivityAttachmentStorage>();
builder.Services.AddScoped<IActivityAttachmentManager, ActivityAttachmentManager>();
builder.Services.AddScoped<IActivityService, ActivityService>();
// SECTION: Industry partners services
builder.Services.AddScoped<IIndustryPartnerService, IndustryPartnerService>();
builder.Services.AddScoped<IIndustryPartnerAttachmentManager, IndustryPartnerAttachmentManager>();
builder.Services.AddScoped<IIndustryPartnerAttachmentStorage, FileSystemIndustryPartnerAttachmentStorage>();
builder.Services.AddSingleton<IndustryPartnerAttachmentValidator>();
builder.Services.AddScoped<IActivityDeleteRequestService, ActivityDeleteRequestService>();
builder.Services.AddScoped<IActivityNotificationService, ActivityNotificationService>();
builder.Services.AddScoped<IActivityTypeService, ActivityTypeService>();
builder.Services.AddScoped<IActivityExportService, ActivityExportService>();
builder.Services.Configure<UserLifecycleOptions>(
    builder.Configuration.GetSection("UserLifecycle"));
builder.Services.AddOptions<AdminLoginMonitoringOptions>()
    .Bind(builder.Configuration.GetSection(AdminLoginMonitoringOptions.SectionName))
    .ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<AdminLoginMonitoringOptions>, AdminLoginMonitoringOptionsValidator>();
builder.Services.AddOptions<AdminRecoveryOptions>()
    .Bind(builder.Configuration.GetSection(AdminRecoveryOptions.SectionName))
    .ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<AdminRecoveryOptions>, AdminRecoveryOptionsValidator>();
builder.Services.AddOptions<ErpUsageOptions>()
    .Bind(builder.Configuration.GetSection(ErpUsageOptions.SectionName))
    .ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<ErpUsageOptions>, ErpUsageOptionsValidator>();
builder.Services.AddOptions<ConferenceOptions>()
    .Bind(builder.Configuration.GetSection(ConferenceOptions.SectionName))
    .ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<ConferenceOptions>, ConferenceOptionsValidator>();
builder.Services.Configure<IprAttachmentOptions>(
    builder.Configuration.GetSection("IprAttachments"));
builder.Services.Configure<FfcAttachmentOptions>(
    builder.Configuration.GetSection("FfcAttachments"));
builder.Services.Configure<ArppAttachmentOptions>(
    builder.Configuration.GetSection(ArppAttachmentOptions.SectionName));
builder.Services.Configure<FileDownloadOptions>(
    builder.Configuration.GetSection("FileDownload"));
builder.Services.Configure<CompendiumPdfOptions>(
    builder.Configuration.GetSection("CompendiumPdf"));
builder.Services.AddScoped<IprAttachmentStorage>();
builder.Services.AddScoped<IFileSecurityValidator, FileSecurityValidator>();
builder.Services.AddScoped<IFfcAttachmentStorage, FfcAttachmentStorage>();
builder.Services.AddScoped<IIprReadService, IprReadService>();
builder.Services.AddScoped<IIprWriteService, IprWriteService>();
builder.Services.AddScoped<IUserLifecycleService, UserLifecycleService>();
builder.Services.AddHostedService<UserPurgeWorker>();
builder.Services.AddSingleton<IClock, SystemClock>();
// SECTION: Shared Admin module foundations
builder.Services.AddScoped<IAdminTimeService, AdminTimeService>();
builder.Services.AddSingleton<IAdminRoleDescriptorCatalog, AdminRoleDescriptorCatalog>();
builder.Services.AddSingleton<IAdminRoleAccessCatalog, AdminRoleAccessCatalog>();
builder.Services.AddSingleton<IAuditActionPresentationCatalog, AuditActionPresentationCatalog>();
builder.Services.AddSingleton<IAdminClientDescriptorService, AdminClientDescriptorService>();
builder.Services.AddScoped<ProjectManagement.Services.Accounts.IAccountSignInHistoryService, ProjectManagement.Services.Accounts.AccountSignInHistoryService>();
builder.Services.AddSingleton<IAdminCapabilityCatalog, AdminCapabilityCatalog>();
builder.Services.AddSingleton<IAdminAuditPayloadParser, AdminAuditPayloadParser>();
builder.Services.AddSingleton<IAdminAuditEntityLinkResolver, AdminAuditEntityLinkResolver>();
builder.Services.AddSingleton<IAdminWorkerStatusRegistry, AdminWorkerStatusRegistry>();
builder.Services.AddSingleton<IAdminNavigationUrlBuilder, AdminNavigationUrlBuilder>();
builder.Services.AddScoped<IAdminNavigationAccess, AdminNavigationAccess>();
builder.Services.AddScoped<IUserAccountStateResolver, UserAccountStateResolver>();
builder.Services.AddScoped<ISafeCsvWriter, SafeCsvWriter>();
builder.Services.AddScoped<IAdminAuditService, AdminAuditService>();
builder.Services.AddScoped<IAdminExportAuditService, AdminExportAuditService>();
builder.Services.AddScoped<IAdminHierarchyValidationService, AdminHierarchyValidationService>();
builder.Services.AddScoped<IAdminMasterDataCommandService, AdminMasterDataCommandService>();
builder.Services.AddScoped<IMasterDataAdministrationQueryService, MasterDataAdministrationQueryService>();
builder.Services.AddScoped<ProjectManagement.Services.Admin.MasterData.ReferenceLists.IReferenceListService, ProjectManagement.Services.Admin.MasterData.ReferenceLists.ReferenceListService>();
builder.Services.AddScoped<IAdminMasterDataIntegrityService, AdminMasterDataIntegrityService>();
builder.Services.AddScoped<IListOrderNoticeService, ListOrderNoticeService>();
builder.Services.AddScoped<ICelebrationAdministrationService, CelebrationAdministrationService>();
builder.Services.AddScoped<ProjectManagement.Services.Celebrations.ICelebrationWishService, ProjectManagement.Services.Celebrations.CelebrationWishService>();
builder.Services.AddScoped<ProjectManagement.Services.Celebrations.IMyCelebrationService, ProjectManagement.Services.Celebrations.MyCelebrationService>();
builder.Services.AddScoped<ICalendarRecoveryService, CalendarRecoveryService>();
builder.Services.AddScoped<IHolidayAdminService, HolidayAdminService>();
builder.Services.AddScoped<IOfficeCalendarService, OfficeCalendarService>();
builder.Services.AddSingleton<IErpUsageModuleCatalog, ErpUsageModuleCatalog>();
builder.Services.AddScoped<IUserActivityRecorder, UserActivityRecorder>();
builder.Services.AddScoped<IErpUsageQueryService, ErpUsageQueryService>();
builder.Services.AddScoped<IErpCommandAdoptionQueryService, ErpCommandAdoptionQueryService>();
builder.Services.AddScoped<IErpUsagePatternQueryService, ErpUsagePatternQueryService>();
builder.Services.AddHostedService<UserActivityRetentionWorker>();
builder.Services.AddSingleton<IPdfIngestionRunGate, PdfIngestionRunGate>();
builder.Services.AddScoped<IPdfIngestionClusterLock, PdfIngestionClusterLock>();
builder.Services.AddScoped<IPdfIngestionRunHistory, PdfIngestionRunHistory>();
builder.Services.AddScoped<IPdfIngestionCoordinator, PdfIngestionCoordinator>();
builder.Services.AddScoped<IAdminRecoverySummaryService, AdminRecoverySummaryService>();
builder.Services.AddScoped<IAdminRestoreTabsService, AdminRestoreTabsService>();
builder.Services.AddScoped<IProjectRecoveryQueryService, ProjectRecoveryQueryService>();
builder.Services.AddScoped<IDocumentRecoveryQueryService, DocumentRecoveryQueryService>();
builder.Services.AddScoped<IDocumentRecycleService, DocumentRecycleService>();
builder.Services.AddScoped<IAdminMaintenanceSummaryService, AdminMaintenanceSummaryService>();
builder.Services.AddScoped<ILegacyImportPreflightService, LegacyImportPreflightService>();
builder.Services.AddScoped<IAdminDashboardService, AdminDashboardService>();
builder.Services.AddScoped<IAdminHomeService, AdminHomeService>();
builder.Services.AddScoped<IAdminLoginMonitoringService, AdminLoginMonitoringService>();
builder.Services.AddScoped<IAdminUserQueryService, AdminUserQueryService>();
builder.Services.AddScoped<IAdminAccessGovernanceService, AdminAccessGovernanceService>();
builder.Services.AddScoped<IAdminLogQueryService, AdminLogQueryService>();
builder.Services.AddScoped<IDatabaseHealthService, DatabaseHealthService>();
builder.Services.AddScoped<IAdminSystemHealthService, AdminSystemHealthService>();
builder.Services.AddSingleton<IActionTrackerClock, SystemActionTrackerClock>();
builder.Services.AddScoped<ITodoService, TodoService>();
// SECTION: My Notebook services
builder.Services.Configure<NotebookTrashOptions>(builder.Configuration.GetSection(NotebookTrashOptions.SectionName));
builder.Services.AddScoped<INotebookService, NotebookService>();
builder.Services.AddScoped<INotebookSystemItemPreferenceService, NotebookSystemItemPreferenceService>();
builder.Services.AddScoped<INotebookNotificationService, NotebookNotificationService>();
builder.Services.AddHostedService<NotebookTrashRetentionWorker>();
builder.Services.AddScoped<INotebookCardModelFactory, NotebookCardModelFactory>();
builder.Services.AddScoped<INotebookCardRenderer, RazorNotebookCardRenderer>();
builder.Services.AddScoped<INotebookTodoImportService, NotebookTodoImportService>();
// SECTION: Project Ideas services
builder.Services.AddScoped<ProjectManagement.Services.ProjectIdeas.ProjectIdeaReadService>();
builder.Services.AddScoped<ProjectManagement.Services.ProjectIdeas.ProjectIdeaCommandService>();
builder.Services.AddScoped<ProjectManagement.Services.ProjectIdeas.IProjectIdeaCommandService>(serviceProvider =>
    serviceProvider.GetRequiredService<ProjectManagement.Services.ProjectIdeas.ProjectIdeaCommandService>());
builder.Services.AddScoped<ProjectManagement.Services.ProjectIdeas.ProjectIdeaPermissionService>();
builder.Services.AddScoped<ProjectManagement.Services.ProjectIdeas.ProjectIdeaDocumentService>();
// SECTION: IT projects (docs/ux/it-projects.md)
builder.Services.AddScoped<ProjectManagement.Services.ItProjects.IItProjectReadService, ProjectManagement.Services.ItProjects.ItProjectReadService>();
builder.Services.AddScoped<ProjectManagement.Services.ItProjects.IItProjectCommandService, ProjectManagement.Services.ItProjects.ItProjectCommandService>();
builder.Services.AddScoped<ProjectManagement.Services.ItProjects.IItProjectRemarkService, ProjectManagement.Services.ItProjects.ItProjectRemarkService>();
builder.Services.AddScoped<ProjectManagement.Services.ItProjects.IItProjectAttachmentService, ProjectManagement.Services.ItProjects.ItProjectAttachmentService>();
builder.Services.AddScoped<ProjectManagement.Services.ItProjects.IItProjectAttachmentStorage, ProjectManagement.Services.ItProjects.FileSystemItProjectAttachmentStorage>();
builder.Services.AddSingleton<ProjectManagement.Services.ItProjects.ItProjectAttachmentValidator>();
// SECTION: Project Officer workspace services
builder.Services.AddScoped<ProjectManagement.Services.Navigation.DefaultLandingPageResolver>();
builder.Services.AddScoped<ProjectManagement.Services.Workspace.ProjectOfficerWorkspaceService>();
builder.Services.AddScoped<ProjectManagement.Services.Workspace.BriefingDeskCommandService>();
builder.Services.AddScoped<ProjectManagement.Services.Workspace.IProjectOfficerConferenceActionQuery, ProjectManagement.Services.Workspace.ProjectOfficerConferenceActionQuery>();
builder.Services.AddScoped<ProjectManagement.Services.Workspace.IOfficerWorkloadReadService, ProjectManagement.Services.Workspace.OfficerWorkloadReadService>();
builder.Services.AddScoped<ProjectManagement.Services.Workspace.IItoWorkspaceQuery, ProjectManagement.Services.Workspace.ItoWorkspaceQuery>();
builder.Services.AddScoped<ProjectManagement.Services.Workspace.IConferenceProjectScopeService, ProjectManagement.Services.Workspace.ConferenceProjectScopeService>();
builder.Services.AddScoped<ProjectManagement.Services.Workspace.IOfficerConferenceReadService, ProjectManagement.Services.Workspace.OfficerConferenceReadService>();
builder.Services.AddScoped<ProjectManagement.Services.ConferenceRemarks.IConferenceRemarkCommandService, ProjectManagement.Services.ConferenceRemarks.ConferenceRemarkCommandService>();
builder.Services.AddScoped<ProjectManagement.Services.Workspace.IConferenceTaskCommandService, ProjectManagement.Services.Workspace.ConferenceTaskCommandService>();
builder.Services.AddScoped<ProjectManagement.Services.Workspace.IConferenceIdeaCommandService, ProjectManagement.Services.Workspace.ConferenceIdeaCommandService>();
builder.Services.AddScoped<ProjectManagement.Services.Workspace.CommandWorkspaceService>();
builder.Services.AddScoped<ProjectManagement.Services.Workspace.CommandDeskService>();
builder.Services.AddScoped<ProjectManagement.Services.Workspace.ProjectRecordHealthService>();
builder.Services.AddScoped<ProjectManagement.Services.Workspace.WorkspaceNudgeService>();
builder.Services.AddScoped<ActionTaskPermissionService>();
builder.Services.AddScoped<ActionTaskReportBuilder>();
builder.Services.AddScoped<ActionTaskRouteStateHelper>();
builder.Services.AddScoped<ActionTaskMyWorkQueueBuilder>();
builder.Services.AddScoped<ActionTaskCommandCentreSummaryBuilder>();
builder.Services.AddScoped<ActionTaskUserLookupService>();
builder.Services.AddScoped<ActionTaskInspectorReadModelBuilder>();
builder.Services.AddScoped<ActionTaskSprintWorkspaceSummaryBuilder>();
builder.Services.AddScoped<ActionTaskSprintBoardStateBuilder>();
builder.Services.AddScoped<ActionTaskQueryService>();
builder.Services.AddScoped<ActionTaskWorkspaceBuilder>();
builder.Services.AddScoped<ActionTaskWorkflowPolicy>();
builder.Services.AddScoped<ActionSprintWorkflowPolicy>();
builder.Services.AddScoped<ActionSprintService>();
builder.Services.AddScoped<IActionTaskNotificationService, ActionTaskNotificationService>();
builder.Services.AddScoped<IActionTaskService, ActionTaskService>();
builder.Services.AddScoped<IActionTaskCollaborationService, ActionTaskCollaborationService>();
builder.Services.Configure<TodoOptions>(
    builder.Configuration.GetSection("Todo"));
builder.Services.AddScoped<ILoginAnalyticsService, LoginAnalyticsService>();
builder.Services.AddScoped<IProjectPulseService, ProjectPulseService>();
builder.Services.AddScoped<IDashboardAnalyticsService, DashboardAnalyticsService>();
builder.Services.AddScoped<IOpsSignalsService, OpsSignalsService>();
builder.Services.AddScoped<ISearchHealthService, SearchHealthService>();
builder.Services.AddHostedService<LoginAggregationWorker>();
builder.Services.AddHostedService<TodoPurgeWorker>();
builder.Services.AddHostedService<ProjectRetentionWorker>();
builder.Services.AddScoped<PlanDraftService>();
builder.Services.AddScoped<PlanApprovalService>();
builder.Services.AddScoped<IPlannedTimelineValidationService, PlannedTimelineValidationService>();
builder.Services.AddScoped<INavigationProvider, RoleBasedNavigationProvider>();

// SECTION: Proliferation read-model services
// Shared aggregate reader used by overview, tracker, summary and export services.
builder.Services.AddScoped<ProliferationAggregateReadService>();
builder.Services.AddScoped<ProliferationOverviewService>();
builder.Services.AddScoped<IProliferationSummaryReadService, ProliferationSummaryReadService>();
builder.Services.AddScoped<ProliferationDataQualityService>();
builder.Services.AddScoped<ProliferationChronologyQualityService>();
builder.Services.AddScoped<IProliferationProjectReadService, ProliferationProjectReadService>();

// SECTION: Shared formal project reporting facts
builder.Services.AddScoped<IProjectFormalUpdateFactsResolver, ProjectFormalUpdateFactsResolver>();
builder.Services.AddScoped<IProjectSupplyOrderValueResolver, ProjectSupplyOrderValueResolver>();
builder.Services.AddScoped<IProjectLatestExternalRemarkService, ProjectLatestExternalRemarkService>();

// SECTION: Project reports
builder.Services.AddScoped<IArppFyProjectUpdateService, ArppFyProjectUpdateService>();
builder.Services.AddScoped<IArppFyProjectUpdateExportService, ArppFyProjectUpdateExportService>();
builder.Services.AddScoped<ArppFyProjectUpdateWordBuilder>();
builder.Services.AddScoped<ArppFyProjectUpdatePdfBuilder>();
builder.Services.AddScoped<ArppFyProjectUpdateExcelBuilder>();

// SECTION: Project briefing decks
builder.Services.AddScoped<IProjectBriefingSelectionService, ProjectBriefingSelectionService>();
builder.Services.AddScoped<IProjectBriefingCostResolver, ProjectBriefingCostResolver>();
builder.Services.AddScoped<IProjectBriefingExternalStatusService, ProjectBriefingExternalStatusService>();
builder.Services.AddScoped<IProjectBriefingUpdateSheetFactsResolver, ProjectBriefingUpdateSheetFactsResolver>();
builder.Services.AddScoped<IProjectBriefingPhotoLoader, ProjectBriefingPhotoLoader>();
builder.Services.AddScoped<IProjectBriefingDeckRoleResolver, ProjectBriefingDeckRoleResolver>();
builder.Services.AddScoped<IProjectBriefingDeckService, ProjectBriefingDeckService>();
builder.Services.AddScoped<IProjectBriefingInstitutionalProfileService, ProjectBriefingInstitutionalProfileService>();
builder.Services.AddScoped<IProjectBriefingDataService, ProjectBriefingDataService>();
builder.Services.AddScoped<IProjectBriefingPowerPointExportService, ProjectBriefingPowerPointExportService>();
builder.Services.AddSingleton<IProjectBriefingSlideComposer, ProjectBriefingSlideComposer>();

// SECTION: Simulators Compendium (Projects module)
builder.Services.AddScoped<ICompendiumReadService, CompendiumReadService>();
builder.Services.AddScoped<ICompendiumExportService, CompendiumExportService>();
builder.Services.AddScoped<ICompendiumPdfReportBuilder, CompendiumPdfReportBuilder>();

// SECTION: Project publications and capability brochure
builder.Services.AddProjectPublications();
builder.Services.AddScoped<ProliferationSubmissionService>();
builder.Services.AddScoped<ProliferationManageService>();
// SECTION: Proliferation reports services
builder.Services.AddOptions<ProliferationExportOptions>()
    .Bind(builder.Configuration.GetSection(ProliferationExportOptions.SectionName));
builder.Services.AddScoped<ProliferationReportsService>();
builder.Services.AddScoped<ProliferationAnalysisService>();
builder.Services.AddScoped<ProliferationAnalysisExcelBuilder>();
builder.Services.AddSingleton<IWorkflowStageMetadataProvider, WorkflowStageMetadataProvider>();
builder.Services.AddSingleton<IWorkflowChecklistProvider, WorkflowChecklistProvider>();
builder.Services.AddScoped<IProjectStageWorkflowPolicy, ProjectStageWorkflowPolicy>();
builder.Services.AddScoped<IStageStartInferenceService, StageStartInferenceService>();
builder.Services.AddScoped<IProjectPositionAsOfService, ProjectPositionAsOfService>();
builder.Services.AddScoped<StageRulesService>();
builder.Services.AddScoped<StageProgressService>();
builder.Services.AddScoped<IStageValidationService, StageValidationService>();
builder.Services.AddScoped<IActualTimelineValidationService, ActualTimelineValidationService>();
builder.Services.AddScoped<StageRequestService>();
// SECTION: Plan realignment services
builder.Services.AddScoped<IPlanRealignment, PlanRealignmentService>();
builder.Services.AddScoped<StageDirectApplyService>();
builder.Services.AddScoped<StageBackfillService>();
builder.Services.AddScoped<StageActualsUpdateService>();
builder.Services.AddScoped<ActualCorrectionProposalService>();
builder.Services.AddScoped<HistoricalStageRecordService>();
builder.Services.AddScoped<StageDecisionService>();
builder.Services.AddScoped<StageApprovalSequenceService>();
builder.Services.AddScoped<PlanSnapshotService>();
builder.Services.AddScoped<PlanCompareService>();
builder.Services.AddScoped<IApprovalQueueService, ApprovalQueueService>();
builder.Services.AddScoped<RepositoryDocumentDeleteApprovalService>();
builder.Services.AddScoped<ApprovalDecisionService>();
builder.Services.AddScoped<IAuthoritativeIpaPositionResolver, AuthoritativeIpaPositionResolver>();
builder.Services.AddScoped<IArppIpaStageAuthorityService, ArppIpaStageAuthorityService>();
builder.Services.AddScoped<IArppIpaStageSynchronizer, ArppIpaStageSynchronizer>();
builder.Services.AddScoped<IArppReadService, ArppReadService>();
builder.Services.AddScoped<IArppLibraryService, ArppLibraryService>();
builder.Services.AddScoped<IArppReferenceDataService, ArppReferenceDataService>();
builder.Services.AddScoped<IArppCommandService, ArppCommandService>();
builder.Services.AddScoped<IArppReconciliationService, ArppReconciliationService>();
builder.Services.AddScoped<IArppAttachmentStorage, FileSystemArppAttachmentStorage>();
builder.Services.AddScoped<IArppAttachmentService, ArppAttachmentService>();
builder.Services.AddScoped<ArppExcelWorkbookBuilder>();
builder.Services.AddScoped<IArppExportService, ArppExportService>();
builder.Services.AddScoped<ProjectFactsService>();
builder.Services.AddSingleton<ProjectContentAuditQueue>();
builder.Services.AddSingleton<IProjectContentAuditQueue>(serviceProvider =>
    serviceProvider.GetRequiredService<ProjectContentAuditQueue>());
builder.Services.AddHostedService<ProjectContentAuditQueue>(serviceProvider =>
    serviceProvider.GetRequiredService<ProjectContentAuditQueue>());
builder.Services.AddScoped<IProjectContentService, ProjectContentService>();
builder.Services.AddScoped<ProjectFactsReadService>();
builder.Services.AddScoped<ProcurementFactAvailabilityService>();
builder.Services.AddScoped<IProjectCostResolver, ProjectCostResolver>();
builder.Services.AddScoped<ProjectProcurementReadService>();
builder.Services.AddScoped<CompletedProjectsSummaryService>();
builder.Services.AddScoped<ProjectProliferationProfileService>();
builder.Services.AddScoped<ProjectTimelineReadService>();
builder.Services.AddScoped<ProjectLifecycleService>();
builder.Services.AddScoped<ProjectTotService>();
builder.Services.AddScoped<ProjectTotTrackerReadService>();
builder.Services.AddScoped<ProjectTotRegisterFactsService>();
builder.Services.AddScoped<ProliferationTrackerReadService>();
builder.Services.AddScoped<ProjectCommentService>();
builder.Services.AddScoped<ProjectRemarksPanelService>();
builder.Services.AddSingleton<IMarkdownRenderer, MarkdownRenderer>();
builder.Services.AddScoped<ProjectModerationService>();
builder.Services.AddScoped<IRemarkService, RemarkService>();
builder.Services.AddScoped<INotificationPreferenceService, NotificationPreferenceService>();
builder.Services.AddScoped<IRemarkNotificationService, RemarkNotificationService>();
builder.Services.AddScoped<IPlanNotificationService, PlanNotificationService>();
builder.Services.AddScoped<IStageNotificationService, StageNotificationService>();
builder.Services.AddScoped<IDocumentNotificationService, DocumentNotificationService>();
builder.Services.AddScoped<IRoleNotificationService, RoleNotificationService>();
builder.Services.AddSingleton<IRemarkMetrics, RemarkMetrics>();
builder.Services.AddScoped<NotificationPublisher>();
builder.Services.AddScoped<INotificationOutboxWriter>(serviceProvider =>
    serviceProvider.GetRequiredService<NotificationPublisher>());
builder.Services.AddScoped<INotificationDeliveryService, NotificationDeliveryService>();
builder.Services.AddScoped<TransactionalNotificationQueue>();
builder.Services.AddHostedService<NotificationDispatcher>();
builder.Services.AddOptions<CalendarNoticeOptions>()
    .Bind(builder.Configuration.GetSection(CalendarNoticeOptions.SectionName));
builder.Services.AddScoped<CalendarNotices>();
builder.Services.AddScoped<CalendarNoticePreference>();
builder.Services.AddHostedService<CalendarNoticeWorker>();
builder.Services.AddOptions<NotificationRetentionOptions>()
    .Bind(builder.Configuration.GetSection("Notifications:Retention"));
builder.Services.AddHostedService<NotificationRetentionService>();
builder.Services.AddOptions<AuditRetentionOptions>()
    .Bind(builder.Configuration.GetSection(AuditRetentionOptions.SectionName))
    .Validate(options => !options.Enabled || options.RetentionDays >= 30,
        "Audit retention must be disabled or retain at least 30 days of records.")
    .Validate(options => options.BatchSize is >= 100 and <= 25000,
        "Audit retention batch size must be between 100 and 25000.")
    .ValidateOnStart();
builder.Services.AddHostedService<AuditRetentionWorker>();
builder.Services.AddScoped<UserNotificationService>();
builder.Services.AddOptions<ChatOptions>()
    .Bind(builder.Configuration.GetSection(ChatOptions.SectionName));
builder.Services.AddSingleton<ChatPresenceTracker>();
builder.Services.AddSingleton<ChatConnectionRegistry>();
builder.Services.AddScoped<ChatConnectionRevalidator>();
builder.Services.AddScoped<ChatService>();
builder.Services.AddScoped<ChatAccess>();
builder.Services.AddScoped<ChatLinkPreviewService>();
builder.Services.AddScoped<ChatAttachmentService>();
builder.Services.AddScoped<ChatStorageService>();
builder.Services.AddSingleton<IChatDiskSpace, ChatDiskSpace>();
builder.Services.AddHostedService<ChatAttachmentCleanupWorker>();
builder.Services.AddHostedService<ChatConnectionRevalidationWorker>();
builder.Services.AddScoped<ChatGroupService>();
builder.Services.AddScoped<IDocumentService, DocumentService>();
builder.Services.AddSingleton<IDocumentPreviewTokenService, DocumentPreviewTokenService>();
builder.Services.AddScoped<IDocumentRequestService, DocumentRequestService>();
builder.Services.AddScoped<IDocumentDecisionService, DocumentDecisionService>();
builder.Services.AddScoped<PlanReadService>();
builder.Services.AddScoped<PlanGenerationService>();

builder.Services.AddScoped<IScheduleEngine, ScheduleEngine>();
builder.Services.AddScoped<IForecastWriter, ForecastWriter>();
builder.Services.AddScoped<ForecastBackfillService>();
builder.Services.AddScoped<ProjectMetaChangeRequestService>();
builder.Services.AddScoped<ProjectMetaChangeDecisionService>();
builder.Services.AddScoped<ProjectCategoryHierarchyService>();
builder.Services.AddScoped<IProjectImportService, ProjectImportService>();
builder.Services.AddScoped<IProjectAnalyticsService, ProjectAnalyticsService>();
builder.Services.AddScoped<IArppAnalyticsService, ArppAnalyticsService>();
builder.Services.AddSingleton<ProjectManagement.Services.Analytics.Presentation.IArppProgressSlideComposer, ProjectManagement.Services.Analytics.Presentation.ArppProgressSlideComposer>();
builder.Services.AddScoped<IPortfolioAnalyticsService, PortfolioAnalyticsService>();
builder.Services.AddScoped<IArVrImpactAnalyticsService, ArVrImpactAnalyticsService>();
builder.Services.AddSingleton<IProjectTotExcelWorkbookBuilder, ProjectTotExcelWorkbookBuilder>();
builder.Services.AddScoped<OngoingProjectsReadService>();
builder.Services.AddScoped<ProjectRegisterFactsService>();
builder.Services.AddSingleton<IProjectRegisterExcelBuilder, ProjectRegisterExcelBuilder>();
builder.Services.AddScoped<IOngoingProjectsExcelBuilder, OngoingProjectsExcelBuilder>();

builder.Services.AddSingleton<IVisitExcelWorkbookBuilder, VisitExcelWorkbookBuilder>();
builder.Services.AddSingleton<IVisitPdfReportBuilder, VisitPdfReportBuilder>();
builder.Services.AddSingleton<ISocialMediaExcelWorkbookBuilder, SocialMediaExcelWorkbookBuilder>();
builder.Services.AddSingleton<ISocialMediaPdfReportBuilder, SocialMediaPdfReportBuilder>();
builder.Services.AddSingleton<IProliferationExcelWorkbookBuilder, ProliferationExcelWorkbookBuilder>();
// SECTION: Proliferation reports Excel builder
builder.Services.AddSingleton<IIprExcelWorkbookBuilder, IprExcelWorkbookBuilder>();
builder.Services.AddSingleton<ICompletedProjectsSummaryExcelBuilder, CompletedProjectsSummaryExcelBuilder>();
builder.Services.AddScoped<VisitTypeService>();
builder.Services.AddScoped<SocialMediaEventTypeService>();
builder.Services.AddScoped<SocialMediaPlatformService>();
builder.Services.AddScoped<VisitService>();
builder.Services.AddScoped<SocialMediaEventService>();
builder.Services.AddScoped<IProjectTotExportService, ProjectTotExportService>();
builder.Services.AddScoped<IProliferationExportService, ProliferationExportService>();
builder.Services.AddScoped<IVisitExportService, VisitExportService>();
builder.Services.AddScoped<ISocialMediaExportService, SocialMediaExportService>();
builder.Services.AddScoped<IIprExportService, IprExportService>();
builder.Services.AddScoped<IVisitPhotoService, VisitPhotoService>();
builder.Services.AddScoped<ISocialMediaEventPhotoService, SocialMediaEventPhotoService>();
builder.Services.AddScoped<TrainingTrackerReadService>();
builder.Services.AddScoped<TrainingWriteService>();
builder.Services.AddScoped<ITrainingNotificationService, TrainingNotificationService>();
builder.Services.AddScoped<ITrainingExportService, TrainingExportService>();
builder.Services.AddScoped<IFfcPortfolioService, FfcPortfolioService>();
builder.Services.AddScoped<IFfcFootprintService, FfcFootprintService>();
builder.Services.AddScoped<IFfcPresentationDataService, FfcPresentationDataService>();
builder.Services.AddScoped<IFfcPowerPointExportService, FfcPowerPointExportService>();
builder.Services.AddSingleton<IFfcPresentationMapRenderer, FfcPresentationMapRenderer>();
builder.Services.AddSingleton<IFfcSlideComposer, FfcSlideComposer>();
builder.Services.AddSingleton<ProjectManagement.Services.Analytics.Presentation.ICoeSlideComposer, ProjectManagement.Services.Analytics.Presentation.CoeSlideComposer>();
builder.Services.AddScoped<ProjectManagement.Services.Analytics.Presentation.ICoeSlideCostReader, ProjectManagement.Services.Analytics.Presentation.CoeSlideCostReader>();
builder.Services.AddScoped<IFfcProgressService, FfcProgressService>();
builder.Services.AddScoped<IFfcQueryService, FfcQueryService>();
builder.Services.AddSingleton<FfcDetailedWordDocumentBuilder>();
builder.Services.AddSingleton<FfcDetailedExcelWorkbookBuilder>();
builder.Services.AddScoped<IFfcDetailedTableExportService, FfcDetailedTableExportService>();
builder.Services.AddScoped<IFfcRecordWorkspaceService, FfcRecordWorkspaceService>();
builder.Services.AddScoped<IFfcRecordCommandService, FfcRecordCommandService>();
builder.Services.AddScoped<IFfcProjectCommandService, FfcProjectCommandService>();
builder.Services.AddScoped<IFfcAttachmentCommandService, FfcAttachmentCommandService>();
builder.Services.AddScoped<IProgressReviewService, ProgressReviewService>();
builder.Services.AddSingleton<ITrainingExcelWorkbookBuilder, TrainingExcelWorkbookBuilder>();
builder.Services.AddOptions<ProjectPhotoOptions>()
    .Bind(builder.Configuration.GetSection("ProjectPhotos"));
builder.Services.AddOptions<VisitPhotoOptions>()
    .Bind(builder.Configuration.GetSection("ProjectOfficeReports:VisitPhotos"));
builder.Services.AddOptions<SocialMediaPhotoOptions>()
    .Bind(builder.Configuration.GetSection("ProjectOfficeReports:SocialMediaPhotos"));
builder.Services.AddOptions<TrainingTrackerOptions>()
    .Bind(builder.Configuration.GetSection("ProjectOfficeReports:TrainingTracker"));
builder.Services.AddOptions<ProjectDocumentOptions>()
    .Bind(builder.Configuration.GetSection("ProjectDocuments"))
    .ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<ProjectDocumentOptions>, ProjectDocumentOptionsValidator>();

// SECTION: Centralized transport limit for every configured upload workflow.
// Individual upload services continue to enforce their own lower per-file and per-batch limits.
var configuredMaxBodySizeBytes = UploadRequestLimitResolver.Resolve(builder.Configuration);

builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = configuredMaxBodySizeBytes;
});

builder.Services.Configure<IISServerOptions>(options =>
{
    options.MaxRequestBodySize = configuredMaxBodySizeBytes;
});

builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = configuredMaxBodySizeBytes;
});

builder.Services.AddOptions<ProjectVideoOptions>()
    .Bind(builder.Configuration.GetSection("ProjectVideos"));
builder.Services.AddSingleton<IConfigureOptions<ProjectPhotoOptions>, ProjectPhotoOptionsSetup>();
builder.Services.AddSingleton<IUploadRootProvider, UploadRootProvider>();
builder.Services.AddSingleton<IUploadPathResolver, UploadPathResolver>();
builder.Services.AddSingleton<IFileAccessTokenService, FileAccessTokenService>();
builder.Services.AddScoped<IProtectedFileUrlBuilder, ProtectedFileUrlBuilder>();
builder.Services.AddScoped<IProjectPhotoService, ProjectPhotoService>();
builder.Services.AddScoped<IProjectVideoService, ProjectVideoService>();
builder.Services.AddOptions<ProjectRetentionOptions>()
    .Bind(builder.Configuration.GetSection("Projects:Retention"));
builder.Services.AddScoped<ProliferationProjectsCardExcelWorkbookBuilder>();
builder.Services.AddScoped<ProliferationYearBreakdownCardExcelWorkbookBuilder>();
builder.Services.AddScoped<IProliferationCardExportService, ProliferationCardExportService>();

var enumConverter = new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: true);

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(enumConverter);
});

builder.Services.AddControllers().AddJsonOptions(o =>
{
    o.JsonSerializerOptions.Converters.Add(enumConverter);
});

builder.Services.Configure<ApiBehaviorOptions>(options =>
{
    // SECTION: Notebook API uses a stable validation response contract for client field summaries.
    options.InvalidModelStateResponseFactory = context =>
    {
        var path = context.HttpContext.Request.Path.Value ?? string.Empty;
        if (!path.StartsWith("/api/notebook/", StringComparison.OrdinalIgnoreCase))
        {
            return new BadRequestObjectResult(context.ModelState);
        }

        var errors = context.ModelState
            .Where(entry => entry.Value?.Errors.Count > 0)
            .ToDictionary(
                entry => entry.Key,
                entry => entry.Value!.Errors
                    .Select(error => string.IsNullOrWhiteSpace(error.ErrorMessage)
                        ? error.Exception?.GetBaseException().Message ?? "Invalid value."
                        : error.ErrorMessage)
                    .ToArray());

        return new BadRequestObjectResult(new
        {
            code = "notebook_validation_failed",
            message = "The notebook request contains invalid information.",
            errors
        });
    };
});

// Register email sender
if (!string.IsNullOrWhiteSpace(builder.Configuration["Email:Smtp:Host"]))
{
    builder.Services.AddTransient<IEmailSender, SmtpEmailSender>();
}
else
{
    builder.Services.AddSingleton<IEmailSender, ProjectManagement.Services.NoOpEmailSender>();
}

builder.Services.AddScoped<EnforcePasswordChangeFilter>();
builder.Services.AddRazorPages(options =>
{
    options.Conventions.AuthorizeFolder("/Dashboard");
    // SECTION: Protect the complete Projects/Publications route family.
    options.Conventions.AuthorizeFolder("/Projects/Publications");
    options.Conventions.AuthorizeAreaFolder("Admin", "/");
    options.Conventions.AuthorizeAreaFolder(
        "ProjectOfficeReports",
        "/Visits",
        ProjectOfficeReportsPolicies.ViewVisits);
    options.Conventions.AuthorizeAreaFolder(
        "ProjectOfficeReports",
        "/Training",
        ProjectOfficeReportsPolicies.ViewTrainingTracker);
    options.Conventions.AuthorizeAreaPage(
        "ProjectOfficeReports",
        "/Visits/New",
        ProjectOfficeReportsPolicies.ManageVisits);
    options.Conventions.AuthorizeAreaPage(
        "ProjectOfficeReports",
        "/Visits/Edit",
        ProjectOfficeReportsPolicies.ManageVisits);
    options.Conventions.AuthorizeAreaPage(
        "ProjectOfficeReports",
        "/SocialMedia/Create",
        ProjectOfficeReportsPolicies.ManageSocialMediaEvents);
    options.Conventions.AuthorizeAreaPage(
        "ProjectOfficeReports",
        "/SocialMedia/Edit",
        ProjectOfficeReportsPolicies.ManageSocialMediaEvents);
    options.Conventions.AuthorizeAreaPage(
        "ProjectOfficeReports",
        "/SocialMedia/Delete",
        ProjectOfficeReportsPolicies.ManageSocialMediaEvents);
    options.Conventions.AddPageRoute(
        "/ProjectOfficeReports/Ipr/Index",
        "/ProjectOfficeReports/Patent");
    options.Conventions.AddPageRoute(
        "/ProjectOfficeReports/Ipr/Manage",
        "/ProjectOfficeReports/Patent/Manage");
    options.Conventions.AllowAnonymousToPage("/Index");
    options.Conventions.AllowAnonymousToPage("/Privacy");
    options.Conventions.AllowAnonymousToAreaPage("Identity", "/Account/Login");
})
    .AddViewOptions(options =>
    {
        options.HtmlHelperOptions.ClientValidationEnabled = true;
    })
    .AddMvcOptions(o => o.Filters.Add<EnforcePasswordChangeFilter>());

var connectSrcDirective = BuildConnectSrcDirective(builder.Configuration);
var imgSrcDirective = BuildImgSrcDirective(builder.Configuration);
var styleSrcDirective = BuildStyleSrcDirective(builder.Configuration);
var fontSrcDirective = BuildFontSrcDirective(builder.Configuration);

var developmentLoopbackOrigins = builder.Environment.IsDevelopment()
    ? ResolveDevelopmentLoopbackOrigins(builder.Configuration)
    : Array.Empty<string>();

var app = builder.Build();

app.Logger.LogInformation(
    "Data-protection keys will persist to {Directory}.",
    app.Services.GetRequiredService<IOptions<KeyManagementOptions>>().Value.XmlRepository
        is FileSystemXmlRepository keyRepository
        ? keyRepository.Directory.FullName
        : "(non-filesystem repository)");

if (!app.Environment.IsDevelopment()
    && string.Equals(csb.Username, "postgres", StringComparison.OrdinalIgnoreCase))
{
    app.Logger.LogWarning(
        "The application is connecting with the PostgreSQL superuser account. Use a dedicated PRISM database-owner role with only the permissions required for application access and startup migrations.");
}

// SECTION: Database startup policy
// Every migration shipped in the deployed build is a mandatory part of the deployment
// boundary. The application does not accept traffic until migration closure and physical
// schema validation have both succeeded.
var configuredMigrationPreference =
    app.Configuration.GetValue<bool?>("Database:ApplyMigrationsOnStartup");
const bool applyMigrationsOnStartup = true;
var runSeedersOnStartup = app.Configuration.GetValue<bool>("Database:RunSeedersOnStartup");
var mediaLibraryEnabled = app.Configuration.GetValue<bool?>("MediaLibrary:Enabled") ?? true;

if (configuredMigrationPreference == false)
{
    app.Logger.LogWarning(
        "Database:ApplyMigrationsOnStartup=false is deprecated and ignored. All deployed EF Core migrations are mandatory before startup.");
}

app.Logger.LogInformation(
    "Database startup policy: Environment={Environment}; AutomaticMigrations=Mandatory; RunSeedersOnStartup={RunSeeders}; MediaLibraryEnabled={MediaLibraryEnabled}",
    app.Environment.EnvironmentName,
    runSeedersOnStartup,
    mediaLibraryEnabled);

DatabaseStartupMigrationResult applicationMigrationResult =
    DatabaseStartupMigrationResult.NotApplicable("ApplicationDbContext");
DatabaseStartupMigrationResult mediaMigrationResult =
    DatabaseStartupMigrationResult.NotApplicable("MediaLibraryDbContext");
var databaseIsRelational = false;
var mediaLibraryStartupHealthy = !mediaLibraryEnabled;

try
{
    using var scope = app.Services.CreateScope();
    var applicationDb = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

    if (applicationDb.Database.IsRelational())
    {
        databaseIsRelational = true;
        var connection = applicationDb.Database.GetDbConnection();
        app.Logger.LogInformation(
            "Application database provider: {Provider}; Server: {Server}; Database: {Database}",
            applicationDb.Database.ProviderName,
            connection.DataSource,
            connection.Database);
    }

    var applicationMigrationManifest = MigrationLineageManifest.LoadRequired(
        Path.Combine(app.Environment.ContentRootPath, "Migrations", "immutable-migration-ids.txt"),
        "ApplicationDbContext",
        typeof(ApplicationDbContext).Assembly,
        "ProjectManagement.Migrations.immutable-migration-ids.txt");

    applicationMigrationResult = (await DatabaseStartupMigrator.ApplyDeploymentBoundaryAsync(
        applicationDb,
        app.Logger,
        new[]
        {
            new DatabaseStartupMigrationPlan(
                applicationDb,
                "ApplicationDbContext",
                applyMigrationsOnStartup,
                async cancellationToken =>
                {
                    await ApplicationDatabaseSchemaValidator.ValidateAsync(
                        applicationDb,
                        app.Logger,
                        cancellationToken);

                    if (applicationDb.Database.IsRelational())
                    {
                        await EnsureNotebookVersionSchemaAsync(applicationDb, app.Logger, cancellationToken);
                        await EnsureDocRepoFavouritesSchemaAsync(applicationDb, app.Logger, cancellationToken);
                        await ProjectDocumentSearchVectorMaintenance.ValidateAsync(applicationDb, cancellationToken);
                    }
                },
                applicationMigrationManifest)
        }))[0];

    if (mediaLibraryEnabled)
    {
        try
        {
            var mediaDb = scope.ServiceProvider.GetRequiredService<MediaLibraryDbContext>();
            var mediaMigrationManifest = MigrationLineageManifest.LoadRequired(
                Path.Combine(
                    app.Environment.ContentRootPath,
                    "Features",
                    "MediaLibrary",
                    "Data",
                    "Migrations",
                    "immutable-migration-ids.txt"),
                "MediaLibraryDbContext",
                typeof(MediaLibraryDbContext).Assembly,
                "ProjectManagement.MediaLibrary.Migrations.immutable-migration-ids.txt");

            mediaMigrationResult = (await DatabaseStartupMigrator.ApplyDeploymentBoundaryAsync(
                mediaDb,
                app.Logger,
                new[]
                {
                    new DatabaseStartupMigrationPlan(
                        mediaDb,
                        "MediaLibraryDbContext",
                        applyMigrationsOnStartup,
                        async cancellationToken =>
                        {
                            scope.ServiceProvider
                                .GetRequiredService<MediaLibrarySchemaStatusCache>()
                                .Invalidate();

                            var schema = scope.ServiceProvider.GetRequiredService<IMediaLibrarySchemaService>();
                            var status = await schema.GetStatusAsync(cancellationToken);
                            if (!status.IsCurrent)
                            {
                                throw new InvalidOperationException(
                                    "Media-library schema validation failed after migration. " +
                                    (status.Error ?? $"Reference {status.DiagnosticReference}."));
                            }
                        },
                        mediaMigrationManifest)
                }))[0];

            mediaLibraryStartupHealthy = true;
        }
        catch (Exception exception)
        {
            var diagnosticPath = StartupFailureReporter.TryWrite(
                app.Configuration,
                app.Environment,
                "media-library-startup-gate",
                exception);

            app.Logger.LogCritical(
                exception,
                "Media Library startup migration/readiness failed. The core ERP will continue, but Photos and media workers will remain unavailable until the media schema is corrected. DiagnosticPath={DiagnosticPath}",
                diagnosticPath ?? "(unavailable)");
        }
    }
    else
    {
        app.Logger.LogInformation("Media Library is disabled; its startup migration/readiness gate was skipped.");
    }

    if (runSeedersOnStartup)
    {
        app.Logger.LogWarning("Initial data seeding is enabled for this startup.");
        var isoSeeder = scope.ServiceProvider.GetRequiredService<IsoCountrySeeder>();
        await isoSeeder.RunAsync();
    }
    else
    {
        app.Logger.LogInformation("Initial data seeding is disabled; IsoCountrySeeder was skipped.");
    }
}
catch (Exception exception)
{
    var diagnosticPath = StartupFailureReporter.TryWrite(
        app.Configuration,
        app.Environment,
        "application-database-startup-gate",
        exception);

    app.Logger.LogCritical(
        exception,
        "PRISM application database startup gate failed. DiagnosticPath={DiagnosticPath}",
        diagnosticPath ?? "(unavailable)");
    throw;
}

if (runForecastBackfill)
{
    using var scope = app.Services.CreateScope();
    var service = scope.ServiceProvider.GetRequiredService<ForecastBackfillService>();
    var updated = await service.BackfillAsync();
    app.Logger.LogInformation("Backfilled forecast dates for {Count} stages.", updated);
    return;
}

app.Logger.LogInformation(
    "Using database {Database} on host {Host}; application migration {ApplicationMigration}; media migration {MediaMigration}; media startup healthy={MediaHealthy}",
    csb.Database,
    csb.Host,
    applicationMigrationResult.LatestAppliedMigration ?? (databaseIsRelational ? "(none)" : "(not available)"),
    mediaMigrationResult.LatestAppliedMigration ?? (mediaLibraryEnabled ? "(not available)" : "(disabled)"),
    mediaLibraryStartupHealthy);

if (databaseIsRelational)
{
    app.Logger.LogInformation(
        "ApplicationDbContext migrations are closed and the critical application schema is validated.");
}

app.UseForwardedHeaders();

// ---------- HTTP pipeline ----------
if (app.Environment.IsDevelopment())
{
    // Startup owns migrations in every environment. Development receives detailed
    // diagnostics, but no second HTTP-triggered migration pathway is exposed.
    app.UseDeveloperExceptionPage();
}
else
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();

app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff";
    h["Referrer-Policy"] = "no-referrer";
    h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), browsing-topics=()";

    var isDocumentViewer =
    ctx.Request.Path.StartsWithSegments("/Projects/Documents/View", StringComparison.OrdinalIgnoreCase) ||
    ctx.Request.Path.StartsWithSegments("/DocumentRepository/Documents/View", StringComparison.OrdinalIgnoreCase) ||
    ctx.Request.Path.StartsWithSegments("/DocumentRepository/Documents/Reader", StringComparison.OrdinalIgnoreCase);

    var isDocumentPreview =
        ctx.Request.Path.StartsWithSegments("/Projects/Documents/Preview", StringComparison.OrdinalIgnoreCase);

    var isAttachmentResponse =
        ctx.Request.Path.StartsWithSegments("/files", StringComparison.OrdinalIgnoreCase);

    var isProjectIdeaPreview =
        ctx.Request.Path.StartsWithSegments("/ProjectIdeas/Details", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(ctx.Request.Query["handler"], "Preview", StringComparison.OrdinalIgnoreCase);

    var isDocumentPreviewContext = isDocumentViewer || isDocumentPreview || isAttachmentResponse || isProjectIdeaPreview;

    if (isDocumentPreviewContext)
    {
        // Chrome's PDF viewer ignores content when the response is isolated with
        // COOP. Allow the inline preview to render by opting out for this route.
        h["Cross-Origin-Opener-Policy"] = "unsafe-none";
        // Relax CORP so the browser's extension-based PDF viewers can access the stream.
        h["Cross-Origin-Resource-Policy"] = "cross-origin";
        // Allow self-framing ONLY for these endpoints so the Reader iframe works.
        h["Content-Security-Policy"] = "frame-ancestors 'self'; object-src 'none'";
    }
    else
    {
        h["Cross-Origin-Opener-Policy"] = "same-origin";
        h["Cross-Origin-Resource-Policy"] = "same-origin";
        var devSourcesSuffix = app.Environment.IsDevelopment() && developmentLoopbackOrigins.Length > 0
            ? " " + string.Join(' ', developmentLoopbackOrigins)
            : string.Empty;
        // ----- Content Security Policy -----
        // Calendar and Toast UI rely on runtime <style> injection; scope the allowance to only the
        // routes that need it so other pages remain locked down in production.
        var isCalendarRoute = ctx.Request.Path.StartsWithSegments("/Calendar", StringComparison.OrdinalIgnoreCase);
        var isProjectMetaEditRoute = ctx.Request.Path.StartsWithSegments("/Projects/Meta/Edit", StringComparison.OrdinalIgnoreCase);
        var styleUnsafeInline = app.Environment.IsDevelopment() || isCalendarRoute || isProjectMetaEditRoute
            ? " 'unsafe-inline'"
            : string.Empty;
        var styleSrcDirectiveWithRuntime = $"style-src {styleSrcDirective}{styleUnsafeInline}{devSourcesSuffix}; ";
        var styleSrcAttrDirective = "style-src-attr 'unsafe-inline'; ";
        var styleSrcElemDirective = $"style-src-elem {styleSrcDirective}{styleUnsafeInline}{devSourcesSuffix}; ";

        h["Content-Security-Policy"] =
            "default-src 'self'; " +
            "base-uri 'self'; " +
            "frame-ancestors 'none'; " +
            $"frame-src 'self' data: blob:{devSourcesSuffix}; " +
            $"img-src {imgSrcDirective}{devSourcesSuffix}; " +
            $"script-src 'self'{devSourcesSuffix}; " +
            styleSrcDirectiveWithRuntime +
            styleSrcAttrDirective +
            styleSrcElemDirective +
            $"font-src {fontSrcDirective}{devSourcesSuffix}; " +
            "object-src 'none'; " +
            $"connect-src {connectSrcDirective};";
    }
    await next();
});

var contentTypeProvider = new FileExtensionContentTypeProvider();
contentTypeProvider.Mappings[".geojson"] = "application/geo+json";
contentTypeProvider.Mappings[".topojson"] = "application/json";
// pdf.js ships ES modules, binary character maps and standard fonts: wwwroot/lib/pdfjs-dist for the
// Document Repository viewer, wwwroot/lib/pdfjs for PDF Tools (which fetches its .bcmap files too).
contentTypeProvider.Mappings[".mjs"] = "text/javascript";
contentTypeProvider.Mappings[".bcmap"] = "application/octet-stream";
contentTypeProvider.Mappings[".pfb"] = "application/octet-stream";

// SECTION: Never serve stored uploads as static files.
// Upload storage falls back to wwwroot/uploads when no storage root is configured. Static
// files run before authentication and authorisation, so files there would be reachable by
// anyone on the LAN. Uploads are only ever served through their authorised endpoints.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/uploads", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    await next();
});

app.UseStaticFiles(new StaticFileOptions
{
    ContentTypeProvider = contentTypeProvider,
    OnPrepareResponse = context =>
    {
        // SECTION: Development-only frontend cache prevention.
        // Visual Studio may decline CSS Hot Reload for large stylesheets. Do not let a normal
        // reload reuse an earlier CSS response in that case; production remains fingerprinted
        // through asp-append-version and retains its normal caching behaviour.
        if (app.Environment.IsDevelopment() &&
            (context.Context.Request.Path.StartsWithSegments("/js", StringComparison.OrdinalIgnoreCase)
             || context.Context.Request.Path.StartsWithSegments("/css", StringComparison.OrdinalIgnoreCase)))
        {
            var headers = context.Context.Response.GetTypedHeaders();
            headers.CacheControl = new Microsoft.Net.Http.Headers.CacheControlHeaderValue
            {
                NoStore = true,
                NoCache = true,
                MaxAge = TimeSpan.Zero
            };
            context.Context.Response.Headers.Pragma = "no-cache";
            context.Context.Response.Headers.Expires = "0";
        }
    }
});
app.UseRouting();

// SECTION: Antiforgery header compatibility
// The application standard is X-CSRF-TOKEN. Older JavaScript modules still send
// RequestVerificationToken; copy that value only when the canonical header is absent.
// This preserves existing AJAX workflows while clients are migrated incrementally.
app.Use(async (context, next) =>
{
    const string canonicalHeader = "X-CSRF-TOKEN";
    const string legacyHeader = "RequestVerificationToken";

    if (!context.Request.Headers.ContainsKey(canonicalHeader)
        && context.Request.Headers.TryGetValue(legacyHeader, out var legacyToken)
        && legacyToken.Count > 0
        && !string.IsNullOrWhiteSpace(legacyToken[0]))
    {
        context.Request.Headers[canonicalHeader] = legacyToken;
    }

    await next();
});

app.UseAuthentication();

// After authentication so per-user policies (document uploads) can see the signed-in user.
app.UseRateLimiter();
app.UseAuthorization();
app.UseMiddleware<ErpUsageMiddleware>();
app.UseAntiforgery();

app.MapHub<NotificationsHub>("/hubs/notifications")
    .RequireAuthorization();

app.MapHub<ChatHub>("/hubs/chat")
    .RequireAuthorization();

app.MapControllers();

app.MapPost("/api/usage/heartbeat", async (
        ErpUsageHeartbeatRequest request,
        HttpContext httpContext,
        IAntiforgery antiforgery,
        IErpUsageModuleCatalog moduleCatalog,
        IUserActivityRecorder recorder,
        CancellationToken cancellationToken) =>
    {
        try
        {
            await antiforgery.ValidateRequestAsync(httpContext);
        }
        catch (AntiforgeryValidationException)
        {
            return Results.BadRequest(new { message = "The request could not be validated." });
        }

        var userId = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Results.Unauthorized();
        }

        if (!moduleCatalog.IsKnownModule(request.ModuleKey))
        {
            return Results.BadRequest(new { message = "The ERP module is not recognised." });
        }

        await recorder.RecordAsync(
            userId,
            request.ModuleKey,
            UserActivitySignal.InteractiveHeartbeat,
            cancellationToken: cancellationToken);
        return Results.NoContent();
    })
    .RequireAuthorization();

// Calendar API endpoints
var eventsApi = app.MapGroup("/calendar/events");

static string? NormalizeCalendarOptionalText(string? value)
    => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

// UpdatedAt is also the event's version. PostgreSQL keeps microseconds, so the value given back
// to the page is cut to that; otherwise the page's next edit would never match the stored one.
static DateTimeOffset CalendarVersionNow()
{
    var now = DateTimeOffset.UtcNow;
    return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
}

static IResult CalendarEventChangedElsewhere() => Results.Conflict(new
{
    message = "Someone else changed this event after you opened it."
});

static string? ValidateCalendarEventRequest(CalendarEventDto dto)
{
    var title = dto.Title?.Trim();
    if (string.IsNullOrWhiteSpace(title))
        return "Title is required.";
    if (title.Length > 160)
        return "Title cannot exceed 160 characters.";
    if (dto.Description?.Length > 4000)
        return "Description cannot exceed 4000 characters.";
    if (NormalizeCalendarOptionalText(dto.Location)?.Length > 160)
        return "Location cannot exceed 160 characters.";
    if (dto.EndUtc <= dto.StartUtc)
        return "End date/time must be after the start date/time.";

    var recurrenceRule = NormalizeCalendarOptionalText(dto.RecurrenceRule);
    if (recurrenceRule is null)
    {
        if (dto.RecurrenceUntilUtc.HasValue)
            return "A recurrence end date cannot be supplied for a non-recurring event.";
        return null;
    }

    if (recurrenceRule.Length > 256)
        return "Recurrence rule cannot exceed 256 characters.";

    try
    {
        _ = new Ical.Net.DataTypes.RecurrencePattern(recurrenceRule);
    }
    catch
    {
        return "The recurrence rule is invalid.";
    }

    var frequency = recurrenceRule
        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(part => part.Split('=', 2, StringSplitOptions.TrimEntries))
        .FirstOrDefault(parts => parts.Length == 2 &&
            string.Equals(parts[0], "FREQ", StringComparison.OrdinalIgnoreCase));

    if (frequency is null ||
        !(string.Equals(frequency[1], "WEEKLY", StringComparison.OrdinalIgnoreCase) ||
          string.Equals(frequency[1], "MONTHLY", StringComparison.OrdinalIgnoreCase)))
    {
        return "Only weekly and monthly recurrence are supported.";
    }

    if (dto.RecurrenceUntilUtc.HasValue && dto.RecurrenceUntilUtc.Value < dto.StartUtc)
        return "The recurrence end date cannot be before the event start date.";

    return null;
}

static IEnumerable<CalendarEventVm> BuildCelebrationOccurrences(
    IEnumerable<Celebration> celebrations,
    DateTimeOffset windowStart,
    DateTimeOffset windowEnd,
    IReadOnlyDictionary<string, string>? accountNames = null)
{
    var tz = IstClock.TimeZone;
    var startLocalDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(windowStart, tz).DateTime);

    foreach (var celebration in celebrations)
    {
        var occurrenceDate = CelebrationHelpers.NextOccurrenceLocal(celebration, startLocalDate);
        var attempts = 0;

        while (attempts < 3)
        {
            var startLocal = CelebrationHelpers.ToLocalDateTime(occurrenceDate);
            var endLocal = CelebrationHelpers.ToLocalDateTime(occurrenceDate.AddDays(1));
            var startUtc = startLocal.ToUniversalTime();
            var endUtc = endLocal.ToUniversalTime();

            if (startUtc >= windowEnd)
            {
                break;
            }

            if (endUtc > windowStart)
            {
                var titlePrefix = celebration.EventType switch
                {
                    CelebrationType.Birthday => "Birthday",
                    CelebrationType.Anniversary => "Anniversary",
                    _ => celebration.EventType.ToString()
                };

                yield return new CalendarEventVm(
                    Id: $"celebration-{celebration.Id:N}-{occurrenceDate:yyyyMMdd}",
                    SeriesId: celebration.Id,
                    Title: $"{titlePrefix}: {CelebrationHelpers.DisplayName(celebration, accountNames)}",
                    Start: startUtc,
                    End: endUtc,
                    AllDay: true,
                    Category: "Celebration",
                    Location: null,
                    IsRecurring: true,
                    IsCelebration: true,
                    CelebrationId: celebration.Id,
                    TaskUrl: $"/calendar/events/celebrations/{celebration.Id}/task");
            }

            var nextSearch = occurrenceDate.AddDays(1);
            occurrenceDate = CelebrationHelpers.NextOccurrenceLocal(celebration, nextSearch);
            attempts++;
        }
    }
}

eventsApi.MapGet("", async (ApplicationDbContext db,
                             UserManager<ApplicationUser> users,
                             ClaimsPrincipal user,
                             ILoggerFactory loggerFactory,
                             [FromQuery(Name = "start")] DateTimeOffset start,
                             [FromQuery(Name = "end")] DateTimeOffset end,
                             [FromQuery(Name = "includeCelebrations")] bool? includeCelebrations) =>
{
    if (end <= start)
        return Results.BadRequest("End must be after start.");

    // Guard against huge windows
    if ((end - start).TotalDays > 400)
        end = start.AddDays(400);

    var rows = await db.Events
        .Where(e => !e.IsDeleted &&
               (e.RecurrenceRule != null || (e.StartUtc < end && e.EndUtc > start)))
        .ToListAsync();

    var list = new List<CalendarEventVm>();
    foreach (var ev in rows)
    {
        IEnumerable<RecurrenceExpander.Occ> occs;
        try
        {
            occs = RecurrenceExpander.Expand(ev, start, end, ex => loggerFactory
                .CreateLogger("Calendar")
                .LogWarning(ex, "Recurrence of event {EventId} could not be expanded; it shows as a single occurrence.", ev.Id));
        }
        catch { occs = Array.Empty<RecurrenceExpander.Occ>(); }

        foreach (var o in occs)
        {
            list.Add(new CalendarEventVm(
                Id: o.InstanceId,
                SeriesId: ev.Id,
                Title: ev.Title,
                Start: o.Start,
                End: o.End,
                AllDay: ev.IsAllDay,
                Category: ev.Category.ToString(),
                Location: ev.Location,
                IsRecurring: !string.IsNullOrWhiteSpace(ev.RecurrenceRule),
                IsCelebration: false,
                CelebrationId: null,
                // The date that was clicked, for a repeating event.
                TaskUrl: string.IsNullOrWhiteSpace(ev.RecurrenceRule)
                    ? $"/calendar/events/{ev.Id}/task"
                    : $"/calendar/events/{ev.Id}/task?occurrence={o.Start.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}",
                UpdatedAt: ev.UpdatedAt));
        }
    }

    bool shouldIncludeCelebrations;
    if (includeCelebrations.HasValue)
    {
        shouldIncludeCelebrations = includeCelebrations.Value;
    }
    else
    {
        var currentUser = await users.GetUserAsync(user);
        shouldIncludeCelebrations = currentUser?.ShowCelebrationsInCalendar ?? true;
    }

    if (shouldIncludeCelebrations)
    {
        var celebrations = await db.Celebrations
            .AsNoTracking()
            .Where(c => c.DeletedUtc == null)
            .ToListAsync();
        var accountNames = await ProjectManagement.Services.Celebrations.CelebrationAccountNames.LoadAsync(db);
        list.AddRange(BuildCelebrationOccurrences(celebrations, start, end, accountNames));
    }

    // sort by start
    var ordered = list
        .OrderBy(x => x.Start)
        .ThenBy(x => x.Title, StringComparer.OrdinalIgnoreCase)
        .ToList();

    return Results.Ok(ordered);
}).RequireAuthorization();

eventsApi.MapGet("/holidays", async (
        IOfficeCalendarService officeCalendar,
        [FromQuery(Name = "start")] DateTimeOffset start,
        [FromQuery(Name = "end")] DateTimeOffset end,
        CancellationToken cancellationToken) =>
{
    if (end <= start)
    {
        return Results.BadRequest("End must be after start.");
    }

    if ((end - start).TotalDays > 400)
    {
        end = start.AddDays(400);
    }

    var tz = IstClock.TimeZone;
    var localStart = TimeZoneInfo.ConvertTime(start, tz);
    var localEnd = TimeZoneInfo.ConvertTime(end, tz);
    var startDate = DateOnly.FromDateTime(localStart.Date);
    var endDate = DateOnly.FromDateTime(localEnd.Date);
    var days = await officeCalendar.GetCalendarDaysAsync(startDate, endDate, cancellationToken);

    return Results.Ok(days.Select(day => new CalendarHolidayDayVm(
        Date: day.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        IsOfficeClosed: day.IsOfficeClosed,
        ClosureType: day.ClosureType,
        Entries: day.Entries.Select(entry => new CalendarHolidayEntryVm(
            entry.Id,
            entry.Name,
            entry.Type.ToString(),
            entry.IsObservedAsOfficeHoliday,
            entry.AffectsSchedule,
            entry.AuthorityReference)).ToArray())));
}).RequireAuthorization();

eventsApi.MapGet("/{id:guid}", async (Guid id, ApplicationDbContext db) =>
{
    var sanitizer = new HtmlSanitizer();
    var ev = await db.Events.FirstOrDefaultAsync(e => e.Id == id && !e.IsDeleted);
    if (ev == null) return Results.NotFound();
    var html = ev.Description == null ? null : sanitizer.Sanitize(Markdown.ToHtml(ev.Description));
    return Results.Ok(new
    {
        id = ev.Id,
        title = ev.Title,
        start = ev.StartUtc,
        end = ev.EndUtc,
        allDay = ev.IsAllDay,
        category = ev.Category.ToString(),
        location = ev.Location,
        description = html,
        rawDescription = ev.Description,
        recurrenceRule = ev.RecurrenceRule,
        recurrenceUntilUtc = ev.RecurrenceUntilUtc,
        updatedAt = ev.UpdatedAt
    });
}).RequireAuthorization();

eventsApi.MapPost("", async (ApplicationDbContext db,
                           UserManager<ApplicationUser> users,
                           HttpContext ctx,
                           IAuditService audit,
                           CalendarNotices notices,
                           [FromBody] CalendarEventDto dto) =>
{
    var validationError = ValidateCalendarEventRequest(dto);
    if (validationError is not null)
        return Results.BadRequest(validationError);

    var cat = CategoryParser.ParseOrOther(dto.Category);
    var uid = users.GetUserId(ctx.User) ?? "";

    var ev = new Event
    {
        Id = Guid.NewGuid(),
        Title = dto.Title.Trim(),
        Description = NormalizeCalendarOptionalText(dto.Description),
        Category = cat,
        Location = NormalizeCalendarOptionalText(dto.Location),
        StartUtc = dto.StartUtc.ToUniversalTime(),
        EndUtc = dto.EndUtc.ToUniversalTime(),
        IsAllDay = dto.IsAllDay,
        RecurrenceRule = NormalizeCalendarOptionalText(dto.RecurrenceRule),
        RecurrenceUntilUtc = dto.RecurrenceUntilUtc?.ToUniversalTime(),
        CreatedById = uid,
        UpdatedById = uid,
        CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow
    };

    db.Events.Add(ev);
    await CalendarEventAudit.SaveAsync(db, audit, CalendarEventAudit.Created, ev, uid, ctx.User.Identity?.Name,
        alongside: token => notices.QueueChangeAsync(null, ev, uid, token));
    return Results.Created($"/calendar/events/{ev.Id}", new { id = ev.Id });
}).RequireAuthorization(Policies.Calendar.ManageEvents);

eventsApi.MapPut("/{id:guid}", async (ApplicationDbContext db,
                                   UserManager<ApplicationUser> users,
                                   HttpContext ctx,
                                   Guid id,
                                   IAuditService audit,
                                   CalendarNotices notices,
                                   [FromBody] CalendarEventDto dto) =>
{
    var ev = await db.Events.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted);
    if (ev is null) return Results.NotFound();

    var validationError = ValidateCalendarEventRequest(dto);
    if (validationError is not null)
        return Results.BadRequest(validationError);

    // The page says which version it read. If someone else saved since, writing this one would
    // silently undo their change.
    if (dto.ExpectedUpdatedAt is { } expected && expected != ev.UpdatedAt)
        return CalendarEventChangedElsewhere();

    var cat = CategoryParser.ParseOrOther(dto.Category);
    var uid = users.GetUserId(ctx.User) ?? "";

    var before = CalendarEventAudit.Snapshot(ev);
    var was = CalendarNotices.Copy(ev);
    ev.Title = dto.Title.Trim();
    if (dto.Description is not null)
        ev.Description = NormalizeCalendarOptionalText(dto.Description);
    ev.Category = cat;
    ev.Location = NormalizeCalendarOptionalText(dto.Location);
    ev.StartUtc = dto.StartUtc.ToUniversalTime();
    ev.EndUtc = dto.EndUtc.ToUniversalTime();
    ev.IsAllDay = dto.IsAllDay;
    ev.RecurrenceRule = NormalizeCalendarOptionalText(dto.RecurrenceRule);
    ev.RecurrenceUntilUtc = dto.RecurrenceUntilUtc?.ToUniversalTime();
    ev.UpdatedById = uid;
    ev.UpdatedAt = CalendarVersionNow();

    try
    {
        await CalendarEventAudit.SaveAsync(db, audit, CalendarEventAudit.Updated, ev, uid, ctx.User.Identity?.Name, before,
            token => notices.QueueChangeAsync(was, ev, uid, token));
    }
    catch (DbUpdateConcurrencyException)
    {
        // Saved by someone else between the read above and this write.
        return CalendarEventChangedElsewhere();
    }
    return Results.Ok(new { updatedAt = ev.UpdatedAt });
}).RequireAuthorization(Policies.Calendar.ManageEvents);

eventsApi.MapDelete("/{id:guid}", async (Guid id, ApplicationDbContext db, IClock clock, IAuditService audit, CalendarNotices notices, UserManager<ApplicationUser> users, ClaimsPrincipal user) =>
{
    var ev = await db.Events.FirstOrDefaultAsync(e => e.Id == id && !e.IsDeleted);
    if (ev == null) return Results.NotFound();
    ev.IsDeleted = true;
    ev.UpdatedAt = clock.UtcNow;
    ev.UpdatedById = users.GetUserId(user);
    try
    {
        await CalendarEventAudit.SaveAsync(db, audit, CalendarEventAudit.Deleted, ev, ev.UpdatedById, user.Identity?.Name,
            alongside: token => notices.QueueChangeAsync(CalendarNotices.Copy(ev), null, ev.UpdatedById, token));
    }
    catch (DbUpdateConcurrencyException)
    {
        return CalendarEventChangedElsewhere();
    }
    return Results.Ok();
}).RequireAuthorization(Policies.Calendar.ManageEvents);

// Undo for a delete made a moment ago on the Calendar page: the person who deleted an event
// may put it back. Anyone else's deleted event is restored from Admin > Recovery.
eventsApi.MapPost("/{id:guid}/restore", async (Guid id, ApplicationDbContext db, IClock clock, IAuditService audit, CalendarNotices notices, UserManager<ApplicationUser> users, ClaimsPrincipal user) =>
{
    var ev = await db.Events.IgnoreQueryFilters().FirstOrDefaultAsync(e => e.Id == id);
    if (ev == null) return Results.NotFound();
    if (!ev.IsDeleted) return Results.Ok();
    var uid = users.GetUserId(user);
    // Delete records who deleted in UpdatedById.
    if (string.IsNullOrEmpty(uid) || !string.Equals(ev.UpdatedById, uid, StringComparison.Ordinal)) return Results.Forbid();
    ev.IsDeleted = false;
    ev.UpdatedAt = clock.UtcNow;
    ev.UpdatedById = uid;
    await CalendarEventAudit.SaveAsync(db, audit, CalendarEventAudit.Restored, ev, uid, user.Identity?.Name,
        alongside: token => notices.QueueChangeAsync(null, ev, uid, token));
    return Results.Ok();
}).RequireAuthorization(Policies.Calendar.ManageEvents);

eventsApi.MapPost("/preferences/show-celebrations", async (UserManager<ApplicationUser> users,
                                                           ClaimsPrincipal user,
                                                           [FromBody] ShowCelebrationsPreferenceRequest request) =>
{
    if (request is null)
    {
        return Results.BadRequest();
    }

    var appUser = await users.GetUserAsync(user);
    if (appUser is null)
    {
        return Results.Unauthorized();
    }

    appUser.ShowCelebrationsInCalendar = request.ShowCelebrations;
    var result = await users.UpdateAsync(appUser);
    if (!result.Succeeded)
    {
        var errors = result.Errors
            .GroupBy(e => e.Code ?? string.Empty)
            .ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray());
        return Results.ValidationProblem(errors);
    }

    return Results.Ok(new { showCelebrations = appUser.ShowCelebrationsInCalendar });
}).RequireAuthorization();

app.MapNotificationApi();
app.MapChatApi();
app.MapPhotoToolsApi();
app.MapCollageApi();

var projectsApi = app.MapGroup("/api/projects").RequireAuthorization();

projectsApi.MapPost("/{id:int}/archive", async (
    int id,
    HttpContext httpContext,
    ProjectModerationService moderation,
    CancellationToken cancellationToken) =>
{
    if (!IsProjectArchiveActor(httpContext.User))
    {
        return Results.Forbid();
    }

    var userId = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier);
    if (string.IsNullOrEmpty(userId))
    {
        return Results.Unauthorized();
    }

    var result = await moderation.ArchiveAsync(id, userId, cancellationToken);
    return MapProjectModerationResult(result);
});

projectsApi.MapPost("/{id:int}/restore-archive", async (
    int id,
    HttpContext httpContext,
    ProjectModerationService moderation,
    CancellationToken cancellationToken) =>
{
    if (!IsProjectArchiveActor(httpContext.User))
    {
        return Results.Forbid();
    }

    var userId = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier);
    if (string.IsNullOrEmpty(userId))
    {
        return Results.Unauthorized();
    }

    var result = await moderation.RestoreFromArchiveAsync(id, userId, cancellationToken);
    return MapProjectModerationResult(result);
});

projectsApi.MapPost("/{id:int}/trash", async (
    int id,
    HttpContext httpContext,
    ProjectModerationService moderation,
    TrashProjectRequest request,
    CancellationToken cancellationToken) =>
{
    if (!IsProjectArchiveActor(httpContext.User))
    {
        return Results.Forbid();
    }

    var userId = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier);
    if (string.IsNullOrEmpty(userId))
    {
        return Results.Unauthorized();
    }

    var result = await moderation.MoveToTrashAsync(id, userId, request.Reason, cancellationToken);
    return MapProjectModerationResult(result);
});

projectsApi.MapPost("/{id:int}/restore-trash", async (
    int id,
    HttpContext httpContext,
    ProjectModerationService moderation,
    CancellationToken cancellationToken) =>
{
    var userId = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier);
    if (string.IsNullOrEmpty(userId))
    {
        return Results.Unauthorized();
    }

    var result = await moderation.RestoreFromTrashAsync(id, userId, cancellationToken);
    return MapProjectModerationResult(result);
}).RequireAuthorization(AdminPolicies.RecoveryManage);

projectsApi.MapPost("/{id:int}/purge", async (
    int id,
    HttpContext httpContext,
    ProjectModerationService moderation,
    PurgeProjectRequest request,
    CancellationToken cancellationToken) =>
{
    var userId = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier);
    if (string.IsNullOrEmpty(userId))
    {
        return Results.Unauthorized();
    }

    var result = await moderation.PurgeAsync(id, userId, request.RemoveAssets, request.Reason, cancellationToken);
    return MapProjectModerationResult(result);
}).RequireAuthorization(AdminPolicies.RecoveryManage);

var processFlowApi = app.MapGroup("/api/processes/{version}/flow")
    .RequireAuthorization(Policies.Checklist.View);

processFlowApi.MapGet("", async (
    string version,
    ApplicationDbContext db,
    CancellationToken cancellationToken) =>
{
    var normalizedVersion = version?.Trim() ?? string.Empty;
    if (string.IsNullOrWhiteSpace(normalizedVersion))
    {
        return Results.BadRequest("Process version is required.");
    }

    var stages = await db.StageTemplates
        .AsNoTracking()
        .Where(s => s.Version == normalizedVersion)
        .OrderBy(s => s.Sequence)
        .ThenBy(s => s.Code)
        .ToListAsync(cancellationToken);

    if (stages.Count == 0)
    {
        return Results.NotFound();
    }

    var dependencies = await db.StageDependencyTemplates
        .AsNoTracking()
        .Where(d => d.Version == normalizedVersion)
        .ToListAsync(cancellationToken);

    var dependencyLookup = dependencies
        .GroupBy(d => d.FromStageCode, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(
            g => g.Key,
            g => g.Select(d => d.DependsOnStageCode)
                .Where(code => !string.IsNullOrWhiteSpace(code))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            StringComparer.OrdinalIgnoreCase);

    var nodes = stages
        .Select(stage => new ProcessFlowNodeDto(
            stage.Code,
            stage.Name,
            stage.Sequence,
            stage.Optional,
            stage.ParallelGroup,
            dependencyLookup.TryGetValue(stage.Code, out var depends)
                ? depends
                : Array.Empty<string>()))
        .ToList();

    var edges = dependencies
        .Where(dep => !string.IsNullOrWhiteSpace(dep.DependsOnStageCode) && !string.IsNullOrWhiteSpace(dep.FromStageCode))
        .Select(dep => new ProcessFlowEdgeDto(dep.DependsOnStageCode, dep.FromStageCode))
        .Distinct()
        .ToList();

    return Results.Ok(new ProcessFlowDto(normalizedVersion, nodes, edges));
});

var stageChecklistApi = app.MapGroup("/api/processes/{version}/stages/{stageCode}/checklist")
    .RequireAuthorization(Policies.Checklist.View);

stageChecklistApi.MapGet("", async (
    string version,
    string stageCode,
    ApplicationDbContext db,
    UserManager<ApplicationUser> users,
    HttpContext httpContext,
    IClock clock,
    IWorkflowChecklistProvider checklistProvider,
    CancellationToken cancellationToken) =>
{
    if (!TryNormalizeStageRoute(version, stageCode, out var normalizedVersion, out var normalizedStageCode, out var error))
    {
        return Results.BadRequest(error);
    }

    var template = await EnsureChecklistTemplateAsync(db, normalizedVersion, normalizedStageCode,
        users.GetUserId(httpContext.User), clock.UtcNow, true, checklistProvider, cancellationToken);

    if (template is not StageChecklistTemplate checklist)
    {
        return Results.NotFound();
    }

    return Results.Ok(ToDto(checklist));
});

stageChecklistApi.MapPut("/purpose", async (
    string version,
    string stageCode,
    [FromBody] StagePurposeUpdateRequest request,
    ApplicationDbContext db,
    UserManager<ApplicationUser> users,
    HttpContext httpContext,
    IClock clock,
    IWorkflowChecklistProvider checklistProvider,
    CancellationToken cancellationToken) =>
{
    if (!TryNormalizeStageRoute(version, stageCode, out var normalizedVersion, out var normalizedStageCode, out var error))
    {
        return Results.BadRequest(error);
    }

    var template = await EnsureChecklistTemplateAsync(db, normalizedVersion, normalizedStageCode,
        users.GetUserId(httpContext.User), clock.UtcNow, false, checklistProvider, cancellationToken);

    if (template is not StageChecklistTemplate checklist)
    {
        return Results.NotFound();
    }

    if (request.TemplateRowVersion is null || request.TemplateRowVersion.Length == 0)
    {
        return Results.BadRequest("Template row version is required.");
    }

    if (!MatchesRowVersion(request.TemplateRowVersion, checklist.RowVersion))
    {
        return Results.Conflict(new { message = "The stage guidance has been modified by another user." });
    }

    var purpose = request.Purpose?.Trim();
    if (string.IsNullOrWhiteSpace(purpose))
    {
        return Results.BadRequest("Stage purpose is required.");
    }

    if (purpose.Length > 600)
    {
        return Results.BadRequest("Stage purpose cannot exceed 600 characters.");
    }

    var previousPurpose = checklist.Purpose;
    var userId = users.GetUserId(httpContext.User);
    var now = clock.UtcNow;

    checklist.Purpose = purpose;
    checklist.PurposeUpdatedByUserId = userId;
    checklist.PurposeUpdatedOn = now;

    db.StageChecklistAudits.Add(new StageChecklistAudit
    {
        Template = checklist,
        Action = "PurposeUpdated",
        PayloadJson = JsonSerializer.Serialize(new
        {
            Previous = previousPurpose,
            Current = purpose
        }),
        PerformedByUserId = userId,
        PerformedOn = now
    });

    await db.SaveChangesAsync(cancellationToken);
    return Results.Ok(ToDto(checklist));
}).RequireAuthorization(Policies.Checklist.EditPurpose);

stageChecklistApi.MapPost("", async (
    string version,
    string stageCode,
    [FromBody] StageChecklistItemCreateRequest request,
    ApplicationDbContext db,
    UserManager<ApplicationUser> users,
    HttpContext httpContext,
    IClock clock,
    IWorkflowChecklistProvider checklistProvider,
    CancellationToken cancellationToken) =>
{
    if (!TryNormalizeStageRoute(version, stageCode, out var normalizedVersion, out var normalizedStageCode, out var error))
    {
        return Results.BadRequest(error);
    }

    var template = await EnsureChecklistTemplateAsync(db, normalizedVersion, normalizedStageCode,
        users.GetUserId(httpContext.User), clock.UtcNow, false, checklistProvider, cancellationToken);

    if (template is not StageChecklistTemplate checklist)
    {
        return Results.NotFound();
    }

    if (request.TemplateRowVersion is null || request.TemplateRowVersion.Length == 0)
    {
        return Results.BadRequest("Template row version is required.");
    }

    if (!MatchesRowVersion(request.TemplateRowVersion, checklist.RowVersion))
    {
        return Results.Conflict(new { message = "The checklist template has been modified by another user." });
    }

    var text = request.Text?.Trim();
    if (string.IsNullOrWhiteSpace(text))
    {
        return Results.BadRequest("Checklist item text is required.");
    }

    if (text.Length > 512)
    {
        return Results.BadRequest("Checklist item text cannot exceed 512 characters.");
    }

    var userId = users.GetUserId(httpContext.User);
    var now = clock.UtcNow;

    var sequence = request.Sequence ?? (checklist.Items.Count == 0 ? 1 : checklist.Items.Max(i => i.Sequence) + 1);
    sequence = Math.Max(1, sequence);

    if (checklist.Items.Any(i => i.Sequence == sequence))
    {
        foreach (var existing in checklist.Items
                     .Where(i => i.Sequence >= sequence)
                     .OrderByDescending(i => i.Sequence))
        {
            existing.Sequence += 1;
            existing.UpdatedByUserId = userId;
            existing.UpdatedOn = now;
        }
    }

    var item = new StageChecklistItemTemplate
    {
        Template = checklist,
        Text = text,
        Sequence = sequence,
        UpdatedByUserId = userId,
        UpdatedOn = now
    };

    checklist.Items.Add(item);
    checklist.UpdatedByUserId = userId;
    checklist.UpdatedOn = now;

    db.StageChecklistAudits.Add(new StageChecklistAudit
    {
        Template = checklist,
        Item = item,
        Action = "ItemCreated",
        PayloadJson = JsonSerializer.Serialize(new { item.Text, item.Sequence }),
        PerformedByUserId = userId,
        PerformedOn = now
    });

    await db.SaveChangesAsync(cancellationToken);

    return Results.Ok(ToDto(checklist));
}).RequireAuthorization(Policies.Checklist.Edit);

stageChecklistApi.MapPut("/{itemId:int}", async (
    string version,
    string stageCode,
    int itemId,
    [FromBody] StageChecklistItemUpdateRequest request,
    ApplicationDbContext db,
    UserManager<ApplicationUser> users,
    HttpContext httpContext,
    IClock clock,
    IWorkflowChecklistProvider checklistProvider,
    CancellationToken cancellationToken) =>
{
    if (!TryNormalizeStageRoute(version, stageCode, out var normalizedVersion, out var normalizedStageCode, out var error))
    {
        return Results.BadRequest(error);
    }

    var template = await EnsureChecklistTemplateAsync(db, normalizedVersion, normalizedStageCode,
        users.GetUserId(httpContext.User), clock.UtcNow, false, checklistProvider, cancellationToken);

    if (template is not StageChecklistTemplate checklist)
    {
        return Results.NotFound();
    }

    if (request.TemplateRowVersion is null || request.TemplateRowVersion.Length == 0)
    {
        return Results.BadRequest("Template row version is required.");
    }

    if (!MatchesRowVersion(request.TemplateRowVersion, checklist.RowVersion))
    {
        return Results.Conflict(new { message = "The checklist template has been modified by another user." });
    }

    var item = checklist.Items.FirstOrDefault(i => i.Id == itemId);
    if (item is null)
    {
        return Results.NotFound();
    }

    if (request.ItemRowVersion is null || request.ItemRowVersion.Length == 0)
    {
        return Results.BadRequest("Checklist item row version is required.");
    }

    if (!MatchesRowVersion(request.ItemRowVersion, item.RowVersion))
    {
        return Results.Conflict(new { message = "The checklist item has been modified by another user." });
    }

    var text = request.Text?.Trim();
    if (string.IsNullOrWhiteSpace(text))
    {
        return Results.BadRequest("Checklist item text is required.");
    }

    if (text.Length > 512)
    {
        return Results.BadRequest("Checklist item text cannot exceed 512 characters.");
    }

    var userId = users.GetUserId(httpContext.User);
    var now = clock.UtcNow;
    var previousText = item.Text;

    item.Text = text;
    item.UpdatedByUserId = userId;
    item.UpdatedOn = now;

    checklist.UpdatedByUserId = userId;
    checklist.UpdatedOn = now;

    db.StageChecklistAudits.Add(new StageChecklistAudit
    {
        Template = checklist,
        Item = item,
        Action = "ItemUpdated",
        PayloadJson = JsonSerializer.Serialize(new { item.Id, before = previousText, after = text }),
        PerformedByUserId = userId,
        PerformedOn = now
    });

    await db.SaveChangesAsync(cancellationToken);

    return Results.Ok(ToDto(checklist));
}).RequireAuthorization(Policies.Checklist.Edit);

stageChecklistApi.MapDelete("/{itemId:int}", async (
    string version,
    string stageCode,
    int itemId,
    [FromBody] StageChecklistItemDeleteRequest request,
    ApplicationDbContext db,
    UserManager<ApplicationUser> users,
    HttpContext httpContext,
    IClock clock,
    IWorkflowChecklistProvider checklistProvider,
    CancellationToken cancellationToken) =>
{
    if (!TryNormalizeStageRoute(version, stageCode, out var normalizedVersion, out var normalizedStageCode, out var error))
    {
        return Results.BadRequest(error);
    }

    var template = await EnsureChecklistTemplateAsync(db, normalizedVersion, normalizedStageCode,
        users.GetUserId(httpContext.User), clock.UtcNow, false, checklistProvider, cancellationToken);

    if (template is not StageChecklistTemplate checklist)
    {
        return Results.NotFound();
    }

    if (request.TemplateRowVersion is null || request.TemplateRowVersion.Length == 0)
    {
        return Results.BadRequest("Template row version is required.");
    }

    if (!MatchesRowVersion(request.TemplateRowVersion, checklist.RowVersion))
    {
        return Results.Conflict(new { message = "The checklist template has been modified by another user." });
    }

    var item = checklist.Items.FirstOrDefault(i => i.Id == itemId);
    if (item is null)
    {
        return Results.NotFound();
    }

    if (request.ItemRowVersion is null || request.ItemRowVersion.Length == 0)
    {
        return Results.BadRequest("Checklist item row version is required.");
    }

    if (!MatchesRowVersion(request.ItemRowVersion, item.RowVersion))
    {
        return Results.Conflict(new { message = "The checklist item has been modified by another user." });
    }

    var userId = users.GetUserId(httpContext.User);
    var now = clock.UtcNow;

    checklist.Items.Remove(item);
    db.StageChecklistItemTemplates.Remove(item);

    checklist.UpdatedByUserId = userId;
    checklist.UpdatedOn = now;

    db.StageChecklistAudits.Add(new StageChecklistAudit
    {
        Template = checklist,
        Item = item,
        Action = "ItemDeleted",
        PayloadJson = JsonSerializer.Serialize(new { item.Id, item.Text, item.Sequence }),
        PerformedByUserId = userId,
        PerformedOn = now
    });

    await db.SaveChangesAsync(cancellationToken);

    return Results.Ok(ToDto(checklist));
}).RequireAuthorization(Policies.Checklist.Edit);

stageChecklistApi.MapPost("/reorder", async (
    string version,
    string stageCode,
    [FromBody] StageChecklistReorderRequest request,
    ApplicationDbContext db,
    UserManager<ApplicationUser> users,
    HttpContext httpContext,
    IClock clock,
    IWorkflowChecklistProvider checklistProvider,
    CancellationToken cancellationToken) =>
{
    if (!TryNormalizeStageRoute(version, stageCode, out var normalizedVersion, out var normalizedStageCode, out var error))
    {
        return Results.BadRequest(error);
    }

    if (request.Items is null || request.Items.Count == 0)
    {
        return Results.BadRequest("At least one checklist item is required for reordering.");
    }

    var template = await EnsureChecklistTemplateAsync(db, normalizedVersion, normalizedStageCode,
        users.GetUserId(httpContext.User), clock.UtcNow, false, checklistProvider, cancellationToken);

    if (template is not StageChecklistTemplate checklist)
    {
        return Results.NotFound();
    }

    if (request.TemplateRowVersion is null || request.TemplateRowVersion.Length == 0)
    {
        return Results.BadRequest("Template row version is required.");
    }

    if (!MatchesRowVersion(request.TemplateRowVersion, checklist.RowVersion))
    {
        return Results.Conflict(new { message = "The checklist template has been modified by another user." });
    }

    if (request.Items.Count != checklist.Items.Count)
    {
        return Results.BadRequest("All checklist items must be included in the reorder request.");
    }

    if (request.Items.Select(i => i.ItemId).Distinct().Count() != request.Items.Count)
    {
        return Results.BadRequest("Duplicate checklist item identifiers detected in reorder request.");
    }

    if (request.Items.Select(i => i.Sequence).Distinct().Count() != request.Items.Count)
    {
        return Results.BadRequest("Duplicate checklist sequence positions detected in reorder request.");
    }

    var itemsById = checklist.Items.ToDictionary(i => i.Id);
    var orderedDtos = request.Items
        .OrderBy(i => i.Sequence)
        .ThenBy(i => i.ItemId)
        .ToList();

    var userId = users.GetUserId(httpContext.User);
    var now = clock.UtcNow;

    var orderedItems = new List<StageChecklistItemTemplate>(orderedDtos.Count);

    foreach (var dto in orderedDtos)
    {
        if (!itemsById.TryGetValue(dto.ItemId, out var item))
        {
            return Results.BadRequest($"Checklist item {dto.ItemId} was not found in the template.");
        }

        if (dto.RowVersion is null || dto.RowVersion.Length == 0)
        {
            return Results.BadRequest($"Checklist item row version is required for item {dto.ItemId}.");
        }

        if (!MatchesRowVersion(dto.RowVersion, item.RowVersion))
        {
            return Results.Conflict(new { message = $"Checklist item {dto.ItemId} has been modified by another user." });
        }

        item.UpdatedByUserId = userId;
        item.UpdatedOn = now;
        orderedItems.Add(item);
    }

    var auditPayload = orderedDtos
        .Select((dto, index) => new { dto.ItemId, Sequence = index + 1 })
        .ToList();

    var maxExistingSequence = checklist.Items.Count == 0
        ? 0
        : checklist.Items.Max(i => i.Sequence);

    await using var transaction = await RelationalTransactionScope.CreateAsync(db.Database, cancellationToken);

    try
    {
        for (var index = 0; index < orderedItems.Count; index++)
        {
            orderedItems[index].Sequence = maxExistingSequence + 1 + index;
        }

        checklist.UpdatedByUserId = userId;
        checklist.UpdatedOn = now;

        db.StageChecklistAudits.Add(new StageChecklistAudit
        {
            Template = checklist,
            Action = "ItemsReordered",
            PayloadJson = JsonSerializer.Serialize(auditPayload),
            PerformedByUserId = userId,
            PerformedOn = now
        });

        await db.SaveChangesAsync(cancellationToken);

        for (var index = 0; index < orderedItems.Count; index++)
        {
            orderedItems[index].Sequence = index + 1;
        }

        await db.SaveChangesAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);
    }
    catch
    {
        await transaction.RollbackAsync(cancellationToken);
        throw;
    }

    return Results.Ok(ToDto(checklist));
}).RequireAuthorization(Policies.Checklist.Edit);

var proliferationEffectiveApi = app.MapGroup("/api/proliferation/effective")
    .RequireAuthorization(new AuthorizeAttribute { Policy = ProjectOfficeReportsPolicies.ViewProliferationTracker });

proliferationEffectiveApi.MapGet("", async (
    int projectId,
    ProliferationSource source,
    int year,
    ProliferationTrackerReadService readService,
    CancellationToken cancellationToken) =>
{
    var total = await readService.GetEffectiveTotalAsync(projectId, source, year, cancellationToken);
    return Results.Ok(new { projectId, source, year, total });
});

var lookupApi = app.MapGroup("/api/lookups")
    .RequireAuthorization(new AuthorizeAttribute { Roles = "Admin,HoD,Project Officer, Project Office,Comdt,TA,MCO" });

lookupApi.MapGet("/sponsoring-units", async (
    ApplicationDbContext db,
    [FromQuery(Name = "q")] string? query,
    [FromQuery] int page,
    [FromQuery] int pageSize) =>
{
    var term = string.IsNullOrWhiteSpace(query) ? null : query.Trim();
    var currentPage = page < 1 ? 1 : page;
    var size = pageSize < 1 ? 20 : Math.Min(pageSize, 50);

    var units = db.SponsoringUnits
        .AsNoTracking()
        .Where(u => u.IsActive);

    if (!string.IsNullOrEmpty(term))
    {
        units = units.Where(u => EF.Functions.ILike(u.Name, $"%{term}%"));
    }

    var total = await units.CountAsync();
    var items = await units
        .OrderBy(u => u.SortOrder)
        .ThenBy(u => u.Name)
        .Skip((currentPage - 1) * size)
        .Take(size)
        .Select(u => new { id = u.Id, name = u.Name })
        .ToListAsync();

    return Results.Ok(new
    {
        items,
        total,
        page = currentPage,
        pageSize = size
    });
});

lookupApi.MapGet("/projects", async (
    ApplicationDbContext db,
    [FromQuery(Name = "q")] string? query,
    [FromQuery] int page,
    [FromQuery] int pageSize,
    CancellationToken cancellationToken) =>
{
    var term = string.IsNullOrWhiteSpace(query) ? null : query.Trim();
    var currentPage = page < 1 ? 1 : page;
    var size = pageSize < 1 ? 20 : Math.Min(pageSize, 50);

    var projects = db.Projects
        .AsNoTracking()
        .Where(p => !p.IsDeleted && !p.IsArchived && !p.IsBuild);

    if (!string.IsNullOrEmpty(term))
    {
        projects = projects.Where(p => EF.Functions.ILike(p.Name, $"%{term}%"));
    }

    var total = await projects.CountAsync(cancellationToken);
    var items = await projects
        .OrderBy(p => p.Name)
        .Skip((currentPage - 1) * size)
        .Take(size)
        .Select(p => new { id = p.Id, name = p.Name })
        .ToListAsync(cancellationToken);

    return Results.Ok(new
    {
        items,
        total,
        page = currentPage,
        pageSize = size
    });
});

lookupApi.MapGet("/line-directorates", async (
    ApplicationDbContext db,
    [FromQuery(Name = "q")] string? query,
    [FromQuery] int page,
    [FromQuery] int pageSize) =>
{
    var term = string.IsNullOrWhiteSpace(query) ? null : query.Trim();
    var currentPage = page < 1 ? 1 : page;
    var size = pageSize < 1 ? 20 : Math.Min(pageSize, 50);

    var directorates = db.LineDirectorates
        .AsNoTracking()
        .Where(l => l.IsActive);

    if (!string.IsNullOrEmpty(term))
    {
        directorates = directorates.Where(l => EF.Functions.ILike(l.Name, $"%{term}%"));
    }

    var total = await directorates.CountAsync();
    var items = await directorates
        .OrderBy(l => l.SortOrder)
        .ThenBy(l => l.Name)
        .Skip((currentPage - 1) * size)
        .Take(size)
        .Select(l => new { id = l.Id, name = l.Name })
        .ToListAsync();

    return Results.Ok(new
    {
        items,
        total,
        page = currentPage,
        pageSize = size
    });
});

lookupApi.MapGet("/training-types", async (
    ApplicationDbContext db,
    [FromQuery(Name = "q")] string? query,
    [FromQuery] int page,
    [FromQuery] int pageSize,
    CancellationToken cancellationToken) =>
{
    var term = string.IsNullOrWhiteSpace(query) ? null : query.Trim();
    var currentPage = page < 1 ? 1 : page;
    var size = pageSize < 1 ? 20 : Math.Min(pageSize, 50);

    var trainingTypes = db.TrainingTypes
        .AsNoTracking()
        .Where(t => t.IsActive);

    if (!string.IsNullOrEmpty(term))
    {
        trainingTypes = trainingTypes.Where(t => EF.Functions.ILike(t.Name, $"%{term}%"));
    }

    var total = await trainingTypes.CountAsync(cancellationToken);
    var items = await trainingTypes
        .OrderBy(t => t.DisplayOrder)
        .ThenBy(t => t.Name)
        .Skip((currentPage - 1) * size)
        .Take(size)
        .Select(t => new { id = t.Id, name = t.Name })
        .ToListAsync(cancellationToken);

    return Results.Ok(new
    {
        items,
        total,
        page = currentPage,
        pageSize = size
    });
});

eventsApi.MapPost("/{id:guid}/task", async (Guid id, [FromQuery] DateTimeOffset? occurrence, ApplicationDbContext db, IClock clock, ITodoService todos, UserManager<ApplicationUser> users, ClaimsPrincipal user) =>
{
    var ev = await db.Events.FirstOrDefaultAsync(e => e.Id == id && !e.IsDeleted);
    if (ev == null) return Results.NotFound();
    var userId = users.GetUserId(user);
    // A repeating event: the date the person had open, or the next one if none (or no longer a
    // date of the series) was named. The series' first date may be months past.
    var due = RecurrenceExpander.StartNear(ev, occurrence, clock.UtcNow);
    await todos.CreateAsync(userId!, ev.Title, TimeZoneInfo.ConvertTime(due, IstClock.TimeZone));
    return Results.Ok();
}).RequireAuthorization();

eventsApi.MapPost("/celebrations/{id:guid}/task", async (Guid id,
                                                        ApplicationDbContext db,
                                                        ITodoService todos,
                                                        UserManager<ApplicationUser> users,
                                                        ClaimsPrincipal user) =>
{
    var userId = users.GetUserId(user);
    if (string.IsNullOrEmpty(userId)) return Results.Unauthorized();

    var celebration = await db.Celebrations.FirstOrDefaultAsync(x => x.Id == id && x.DeletedUtc == null);
    if (celebration == null) return Results.NotFound();

    var ist = IstClock.TimeZone;
    var nowLocal = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, ist);
    var today = DateOnly.FromDateTime(nowLocal.DateTime);
    var next = CelebrationHelpers.NextOccurrenceLocal(celebration, today);
    var dueLocal = CelebrationHelpers.ToLocalDateTime(next);
    var accountNames = await ProjectManagement.Services.Celebrations.CelebrationAccountNames.LoadAsync(db);
    await todos.CreateAsync(userId, $"Wish {CelebrationHelpers.DisplayName(celebration, accountNames)}", dueLocal);
    return Results.Ok();
}).RequireAuthorization();

app.MapGet("/api/categories/children", async (int parentId, ApplicationDbContext db) =>
{
    var items = await db.ProjectCategories
        .Where(c => c.ParentId == parentId && c.IsActive)
        .OrderBy(c => c.SortOrder)
        .ThenBy(c => c.Name)
        .Select(c => new { id = c.Id, name = c.Name })
        .ToListAsync();

    return Results.Ok(items);
}).RequireAuthorization("Project.Create");

app.MapGet("/Projects/Documents/View", async (
    int documentId,
    HttpContext httpContext,
    ApplicationDbContext db,
    IUserContext userContext,
    IDocumentService documentService,
    IProjectDocumentStorageResolver storageResolver,
    IDocumentPreviewTokenService previewTokenService,
    IOptions<ProjectDocumentTextExtractorOptions> textExtractorOptions,
    [FromQuery(Name = "token")] string? previewToken,
    [FromQuery(Name = "source")] string? previewSource,
    CancellationToken cancellationToken) =>
{
    // SECTION: Authorization
    var principal = userContext.User;
    var userId = userContext.UserId;
    DocumentPreviewTokenPayload? tokenPayload = null;

    if (string.IsNullOrEmpty(userId))
    {
        if (string.IsNullOrWhiteSpace(previewToken) ||
            !previewTokenService.TryValidate(previewToken, out var payload) ||
            payload.DocumentId != documentId ||
            payload.ExpiresAtUtc < DateTimeOffset.UtcNow)
        {
            return Results.Challenge();
        }

        userId = payload.UserId;
        principal = previewTokenService.CreatePrincipal(payload);
        tokenPayload = payload;
    }

    if (string.IsNullOrEmpty(userId) || principal is null)
    {
        return Results.Challenge();
    }

    var document = await db.ProjectDocuments
        .AsNoTracking()
        .Include(d => d.Project)
        .FirstOrDefaultAsync(d => d.Id == documentId, cancellationToken);

    if (document is null || document.Project is null)
    {
        return Results.NotFound();
    }

    if (document.Status != ProjectDocumentStatus.Published || document.IsArchived)
    {
        return Results.NotFound();
    }

    if (!ProjectAccessGuard.CanViewProjectInformation(document.Project, principal))
    {
        return Results.Forbid();
    }

    if (tokenPayload is not null && tokenPayload.FileStamp != document.FileStamp)
    {
        return Results.StatusCode(StatusCodes.Status409Conflict);
    }

    // SECTION: Response caching headers
    var etag = new EntityTagHeaderValue($"\"doc-{document.Id}-v{document.FileStamp}\"");

    var responseHeaders = httpContext.Response.GetTypedHeaders();
    responseHeaders.CacheControl = new CacheControlHeaderValue
    {
        Private = true,
        MaxAge = TimeSpan.FromDays(7)
    };
    responseHeaders.ETag = etag;

    var requestEtags = httpContext.Request.GetTypedHeaders().IfNoneMatch;
    if (requestEtags is not null && requestEtags.Any(tag => tag.Equals(EntityTagHeaderValue.Any) || tag.Equals(etag)))
    {
        return Results.StatusCode(StatusCodes.Status304NotModified);
    }

    // SECTION: Stream resolution
    DocumentStreamResult? streamResult = null;
    var useDerivative = string.Equals(previewSource, "derivative", StringComparison.OrdinalIgnoreCase);
    if (useDerivative
        && ProjectDocumentPreviewHelper.TryGetPdfDerivativeStorageKey(
            document,
            textExtractorOptions.Value,
            storageResolver,
            out var derivativeStorageKey))
    {
        var derivativePath = storageResolver.ResolveAbsolutePath(derivativeStorageKey);
        if (File.Exists(derivativePath))
        {
            var derivativeStream = new FileStream(derivativePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            streamResult = new DocumentStreamResult(
                derivativeStream,
                ProjectDocumentPreviewHelper.GetPdfPreviewFileName(document),
                ProjectDocumentPreviewHelper.PdfContentType,
                derivativeStream.Length,
                document.FileStamp);
        }
    }

    streamResult ??= await documentService.OpenStreamAsync(documentId, cancellationToken);
    if (streamResult is null)
    {
        return Results.NotFound();
    }

    // SECTION: Content headers
    var safeFileName = Path.GetFileName(streamResult.FileName).Replace("\"", string.Empty);
    var disposition = new ContentDispositionHeaderValue("inline")
    {
        FileNameStar = safeFileName,
        FileName = safeFileName
    };

    httpContext.Response.Headers[HeaderNames.ContentDisposition] = disposition.ToString();
    httpContext.Response.ContentType = streamResult.ContentType;
    httpContext.Response.ContentLength = streamResult.Length;

    return Results.File(streamResult.Stream, contentType: streamResult.ContentType, enableRangeProcessing: true);
}).AllowAnonymous();

app.MapGet("/Projects/Documents/Download", async (
    int documentId,
    HttpContext httpContext,
    ApplicationDbContext db,
    IUserContext userContext,
    IDocumentService documentService,
    IDocumentPreviewTokenService previewTokenService,
    [FromQuery(Name = "token")] string? previewToken,
    CancellationToken cancellationToken) =>
{
    // SECTION: Authorization
    var principal = userContext.User;
    var userId = userContext.UserId;
    DocumentPreviewTokenPayload? tokenPayload = null;

    if (string.IsNullOrEmpty(userId))
    {
        if (string.IsNullOrWhiteSpace(previewToken) ||
            !previewTokenService.TryValidate(previewToken, out var payload) ||
            payload.DocumentId != documentId ||
            payload.ExpiresAtUtc < DateTimeOffset.UtcNow)
        {
            return Results.Challenge();
        }

        userId = payload.UserId;
        principal = previewTokenService.CreatePrincipal(payload);
        tokenPayload = payload;
    }

    if (string.IsNullOrEmpty(userId) || principal is null)
    {
        return Results.Challenge();
    }

    var document = await db.ProjectDocuments
        .AsNoTracking()
        .Include(d => d.Project)
        .FirstOrDefaultAsync(d => d.Id == documentId, cancellationToken);

    if (document is null || document.Project is null)
    {
        return Results.NotFound();
    }

    if (document.Status != ProjectDocumentStatus.Published || document.IsArchived)
    {
        return Results.NotFound();
    }

    if (!ProjectAccessGuard.CanViewProjectInformation(document.Project, principal))
    {
        return Results.Forbid();
    }

    if (tokenPayload is not null && tokenPayload.FileStamp != document.FileStamp)
    {
        return Results.StatusCode(StatusCodes.Status409Conflict);
    }

    // SECTION: Stream resolution
    var streamResult = await documentService.OpenStreamAsync(documentId, cancellationToken);
    if (streamResult is null)
    {
        return Results.NotFound();
    }

    // SECTION: Content headers
    var safeFileName = Path.GetFileName(streamResult.FileName).Replace("\"", string.Empty);
    var disposition = new ContentDispositionHeaderValue("attachment")
    {
        FileNameStar = safeFileName,
        FileName = safeFileName
    };

    httpContext.Response.Headers[HeaderNames.ContentDisposition] = disposition.ToString();
    httpContext.Response.ContentType = streamResult.ContentType;
    httpContext.Response.ContentLength = streamResult.Length;

    return Results.File(streamResult.Stream, contentType: streamResult.ContentType);
}).AllowAnonymous();

app.MapRemarkApi();
app.MapMentionApi();
app.MapRazorPages();

// Celebrations endpoints
app.MapGet("/celebrations/upcoming", async (HttpContext ctx, int? window, ApplicationDbContext db) =>
{
    if (!ctx.User.Identity?.IsAuthenticated ?? true) return Results.Unauthorized();
    var ist = IstClock.TimeZone;
    var nowLocal = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, ist);
    var today = DateOnly.FromDateTime(nowLocal.DateTime);
    var win = window is 7 or 15 or 30 ? window.Value : 30;
    var items = await db.Celebrations.AsNoTracking().Where(x => x.DeletedUtc == null).ToListAsync();
    var accountNames = await ProjectManagement.Services.Celebrations.CelebrationAccountNames.LoadAsync(db);
    var list = items.Select(c =>
    {
        var next = CelebrationHelpers.NextOccurrenceLocal(c, today);
        var daysAway = CelebrationHelpers.DaysAway(today, next);
        return new
        {
            id = c.Id,
            eventType = c.EventType.ToString(),
            name = CelebrationHelpers.DisplayName(c, accountNames),
            nextOccurrenceLocal = next.ToString("yyyy-MM-dd"),
            daysAway
        };
    }).Where(x => x.daysAway < win).OrderBy(x => x.nextOccurrenceLocal).ThenBy(x => x.name).ToArray();
    return Results.Json(list);
}).RequireAuthorization();

app.MapPost("/celebrations/{id:guid}/task", async (Guid id, HttpContext ctx, ApplicationDbContext db, ITodoService todo, UserManager<ApplicationUser> users, IAntiforgery anti) =>
{
    await anti.ValidateRequestAsync(ctx);
    var uid = users.GetUserId(ctx.User);
    if (uid == null) return Results.Unauthorized();
    var celebration = await db.Celebrations.FirstOrDefaultAsync(x => x.Id == id && x.DeletedUtc == null);
    if (celebration == null) return Results.NotFound();
    var ist = IstClock.TimeZone;
    var nowLocal = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, ist);
    var today = DateOnly.FromDateTime(nowLocal.DateTime);
    var next = CelebrationHelpers.NextOccurrenceLocal(celebration, today);
    var dueLocal = CelebrationHelpers.ToLocalDateTime(next);
    var accountNames = await ProjectManagement.Services.Celebrations.CelebrationAccountNames.LoadAsync(db);
    await todo.CreateAsync(uid, $"Wish {CelebrationHelpers.DisplayName(celebration, accountNames)}", dueLocal);
    return Results.Ok();
}).RequireAuthorization();

// post-migration diagnostics and explicitly enabled seeders
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    var db = services.GetRequiredService<ApplicationDbContext>();
    if (app.Environment.IsDevelopment() && db.Database.IsRelational())
    {
        var databaseConnectionString = db.Database.GetConnectionString();
        if (!string.IsNullOrEmpty(databaseConnectionString))
        {
            await using var conn = new NpgsqlConnection(databaseConnectionString);
            await conn.OpenAsync();
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "select current_database(), version()";
                await using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    app.Logger.LogInformation(
                        "Connected to database {Database}; {Version}",
                        reader.GetString(0),
                        reader.GetString(1));
                }
            }
            await conn.CloseAsync();
        }
    }

    if (db.Database.IsRelational())
    {
        // Schema changes are exclusively migration-owned. The mandatory startup gate has
        // already verified migration closure and critical physical invariants.
        app.Logger.LogDebug("Post-migration database diagnostics completed.");
    }

    if (runSeedersOnStartup)
    {
        await ProjectManagement.Data.StageFlowSeeder.SeedAsync(services);
        await ProjectManagement.Data.IdentitySeeder.SeedAsync(services);
        app.Logger.LogInformation("Initial StageFlow and Identity seeders completed successfully.");
    }
    else
    {
        app.Logger.LogInformation("Initial StageFlow and Identity seeders were skipped.");
    }

    // SECTION: ARPP-derived IPA stage reconciliation
    // This idempotent startup pass repairs projects linked before the lifecycle
    // synchronization rule was introduced. Normal verification and reconciliation
    // flows keep the stage current transactionally after this initial repair.
    var ipaStageSynchronization = await services
        .GetRequiredService<IArppIpaStageSynchronizer>()
        .SynchronizeAllAsync();

    if (ipaStageSynchronization.ChangedProjectCount > 0)
    {
        app.Logger.LogInformation(
            "Synchronized IPA lifecycle stages for {ProjectCount} projects from published ARPP records.",
            ipaStageSynchronization.ChangedProjectCount);

        var earliestCompletionDate = ipaStageSynchronization.Changes
            .Min(change => change.CompletionDate);
        var latestCompletionDate = ipaStageSynchronization.Changes
            .Max(change => change.CompletionDate);

        await services.GetRequiredService<IAuditService>().LogAsync(
            action: "Arpp.IpaStageStartupReconciled",
            message: $"Reconciled {ipaStageSynchronization.ChangedProjectCount} IPA lifecycle stages from published ARPP records.",
            userName: "PRISM system",
            data: new Dictionary<string, string?>
            {
                ["ChangedProjectCount"] = ipaStageSynchronization.ChangedProjectCount.ToString(),
                ["EvaluatedProjectCount"] = ipaStageSynchronization.EvaluatedProjectCount.ToString(),
                ["EarliestCompletionDate"] = earliestCompletionDate.ToString("yyyy-MM-dd"),
                ["LatestCompletionDate"] = latestCompletionDate.ToString("yyyy-MM-dd")
            });
    }
    else
    {
        app.Logger.LogDebug(
            "Published ARPP records required no IPA lifecycle stage reconciliation.");
    }

    if (ipaStageSynchronization.SupersededRequestCount > 0)
    {
        app.Logger.LogInformation(
            "Superseded {RequestCount} pending IPA stage request(s) because published ARPP records are authoritative.",
            ipaStageSynchronization.SupersededRequestCount);

        await services.GetRequiredService<IAuditService>().LogAsync(
            action: "Arpp.IpaStagePendingRequestsSuperseded",
            message: $"Superseded {ipaStageSynchronization.SupersededRequestCount} pending IPA stage request(s) during startup reconciliation.",
            userName: "PRISM system",
            data: new Dictionary<string, string?>
            {
                ["SupersededRequestCount"] = ipaStageSynchronization.SupersededRequestCount.ToString(),
                ["SourceAction"] = "StartupRepair"
            });
    }

    if (ipaStageSynchronization.DataQualityIssueCount > 0)
    {
        app.Logger.LogWarning(
            "Detected {IssueCount} IPA lifecycle data-quality issue(s): recorded actual start falls after the ARPP-derived completion date.",
            ipaStageSynchronization.DataQualityIssueCount);

        foreach (var issue in ipaStageSynchronization.DataQualityIssues)
        {
            await services.GetRequiredService<IAuditService>().LogAsync(
                action: "Arpp.IpaStageDataQualityIssue",
                message: $"IPA actual start is later than the ARPP-derived completion date for project {issue.ProjectId}.",
                level: "Warning",
                userName: "PRISM system",
                data: new Dictionary<string, string?>
                {
                    ["ProjectId"] = issue.ProjectId.ToString(),
                    ["ActualStart"] = issue.ActualStart.ToString("yyyy-MM-dd"),
                    ["CompletionDate"] = issue.CompletionDate.ToString("yyyy-MM-dd"),
                    ["AuthorityIssueId"] = issue.SourceIssueId.ToString(),
                    ["AuthorityDocument"] = issue.SourceDocumentLabel,
                    ["AuthorityIssueDate"] = issue.SourceIssueDate.ToString("yyyy-MM-dd"),
                    ["SourceAction"] = "StartupRepair"
                });
        }
    }
}


static async Task EnsureNotebookVersionSchemaAsync(
    ApplicationDbContext db,
    ILogger logger,
    CancellationToken cancellationToken = default)
{
    if (!db.Database.IsRelational())
    {
        return;
    }

    // SECTION: Validate Notebook migration ordering and schema compatibility
    var migrations = (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).ToList();
    var moduleIndex = migrations.FindIndex(x => x.EndsWith("_AddNotebookModule", StringComparison.Ordinal));
    var versionIndex = migrations.FindIndex(x => x.EndsWith("_AddNotebookItemVersion", StringComparison.Ordinal));

    if (moduleIndex < 0 || versionIndex < 0 || moduleIndex >= versionIndex)
    {
        var message = "Required Notebook migrations are missing or out of order. AddNotebookModule must precede AddNotebookItemVersion.";
        logger.LogCritical(message);
        throw new InvalidOperationException(message);
    }

    var connection = db.Database.GetDbConnection();
    var shouldClose = false;
    if (connection.State != ConnectionState.Open)
    {
        await connection.OpenAsync(cancellationToken);
        shouldClose = true;
    }

    try
    {
        await using var command = connection.CreateCommand();
        command.CommandText = db.Database.IsNpgsql()
            ? """
              SELECT EXISTS (
                  SELECT 1
                  FROM information_schema.columns
                  WHERE table_schema = current_schema()
                    AND table_name = 'NotebookItems'
                    AND column_name = 'Version'
                    AND data_type = 'uuid'
                    AND is_nullable = 'NO'
              );
              """
            : """
              SELECT CASE WHEN EXISTS (
                  SELECT 1
                  FROM information_schema.columns
                  WHERE table_name = 'NotebookItems'
                    AND column_name = 'Version'
                    AND is_nullable = 'NO'
              ) THEN 1 ELSE 0 END;
              """;

        var result = await command.ExecuteScalarAsync(cancellationToken);
        var valid = result switch
        {
            bool boolean => boolean,
            int number => number == 1,
            long number => number == 1,
            _ => false
        };

        if (!valid)
        {
            var message = "Notebook schema is incompatible: NotebookItems.Version must exist as a non-null uuid column.";
            logger.LogCritical(message);
            throw new InvalidOperationException(message);
        }
    }
    finally
    {
        if (shouldClose)
        {
            await connection.CloseAsync();
        }
    }
}

static async Task EnsureDocRepoFavouritesSchemaAsync(
    ApplicationDbContext db,
    ILogger logger,
    CancellationToken cancellationToken = default)
{
    if (!db.Database.IsRelational())
    {
        return;
    }

    // SECTION: Validate DocRepo favourites migration is applied
    var appliedMigrations = await db.Database.GetAppliedMigrationsAsync(cancellationToken);
    if (!appliedMigrations.Contains("20261119120000_AddDocRepoFavourites"))
    {
        var message = "Required migration 20261119120000_AddDocRepoFavourites has not been applied.";
        logger.LogCritical(message);
        throw new InvalidOperationException(message);
    }

    // SECTION: Validate DocRepo favourites table schema
    var expectedColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Id",
        "UserId",
        "DocumentId",
        "CreatedAtUtc"
    };

    var connection = db.Database.GetDbConnection();
    var shouldClose = false;
    if (connection.State != ConnectionState.Open)
    {
        await connection.OpenAsync(cancellationToken);
        shouldClose = true;
    }

    try
    {
        if (db.Database.IsNpgsql())
        {
            await ValidateDocRepoFavouritesForNpgsqlAsync(connection, expectedColumns, logger, cancellationToken);
        }
        else if (db.Database.IsSqlServer())
        {
            await ValidateDocRepoFavouritesForSqlServerAsync(connection, expectedColumns, logger, cancellationToken);
        }
        else
        {
            logger.LogWarning("Skipping DocRepoFavourites schema validation for unsupported provider.");
        }
    }
    finally
    {
        if (shouldClose)
        {
            await connection.CloseAsync();
        }
    }
}

static async Task ValidateDocRepoFavouritesForNpgsqlAsync(
    DbConnection connection,
    IReadOnlySet<string> expectedColumns,
    ILogger logger,
    CancellationToken cancellationToken)
{
    var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    await using (var columnCommand = connection.CreateCommand())
    {
        columnCommand.CommandText = @"
            SELECT column_name
            FROM information_schema.columns
            WHERE table_schema = current_schema()
              AND table_name = 'DocRepoFavourites';
        ";
        await using var reader = await columnCommand.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            columns.Add(reader.GetString(0));
        }
    }

    if (columns.Count == 0)
    {
        var message = "DocRepoFavourites table is missing.";
        logger.LogCritical(message);
        throw new InvalidOperationException(message);
    }

    var missingColumns = expectedColumns.Where(column => !columns.Contains(column)).ToArray();
    if (missingColumns.Length > 0)
    {
        var message = $"DocRepoFavourites is missing column(s): {string.Join(", ", missingColumns)}.";
        logger.LogCritical(message);
        throw new InvalidOperationException(message);
    }

    await using (var indexCommand = connection.CreateCommand())
    {
        indexCommand.CommandText = @"
            SELECT 1
            FROM pg_indexes
            WHERE schemaname = current_schema()
              AND tablename = 'DocRepoFavourites'
              AND indexname = 'IX_DocRepoFavourites_UserId_DocumentId';
        ";
        var indexExists = await indexCommand.ExecuteScalarAsync(cancellationToken) != null;
        if (!indexExists)
        {
            var message = "DocRepoFavourites is missing the unique index on (UserId, DocumentId).";
            logger.LogCritical(message);
            throw new InvalidOperationException(message);
        }
    }
}

static async Task ValidateDocRepoFavouritesForSqlServerAsync(
    DbConnection connection,
    IReadOnlySet<string> expectedColumns,
    ILogger logger,
    CancellationToken cancellationToken)
{
    var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    await using (var columnCommand = connection.CreateCommand())
    {
        columnCommand.CommandText = @"
            SELECT COLUMN_NAME
            FROM INFORMATION_SCHEMA.COLUMNS
            WHERE TABLE_SCHEMA = 'dbo'
              AND TABLE_NAME = 'DocRepoFavourites';
        ";
        await using var reader = await columnCommand.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            columns.Add(reader.GetString(0));
        }
    }

    if (columns.Count == 0)
    {
        var message = "DocRepoFavourites table is missing.";
        logger.LogCritical(message);
        throw new InvalidOperationException(message);
    }

    var missingColumns = expectedColumns.Where(column => !columns.Contains(column)).ToArray();
    if (missingColumns.Length > 0)
    {
        var message = $"DocRepoFavourites is missing column(s): {string.Join(", ", missingColumns)}.";
        logger.LogCritical(message);
        throw new InvalidOperationException(message);
    }

    await using (var indexCommand = connection.CreateCommand())
    {
        indexCommand.CommandText = @"
            SELECT 1
            FROM sys.indexes i
            WHERE i.is_unique = 1
              AND i.name = 'IX_DocRepoFavourites_UserId_DocumentId'
              AND OBJECT_NAME(i.object_id) = 'DocRepoFavourites';
        ";
        var indexExists = await indexCommand.ExecuteScalarAsync(cancellationToken) != null;
        if (!indexExists)
        {
            var message = "DocRepoFavourites is missing the unique index on (UserId, DocumentId).";
            logger.LogCritical(message);
            throw new InvalidOperationException(message);
        }
    }
}

static bool TryNormalizeStageRoute(string? version, string? stageCode,
    out string normalizedVersion,
    out string normalizedStageCode,
    out string? error)
{
    normalizedVersion = version?.Trim() ?? string.Empty;
    normalizedStageCode = stageCode?.Trim().ToUpperInvariant() ?? string.Empty;

    if (string.IsNullOrWhiteSpace(normalizedVersion))
    {
        error = "Process version is required.";
        return false;
    }

    if (string.IsNullOrWhiteSpace(normalizedStageCode))
    {
        error = "Stage code is required.";
        return false;
    }

    error = null;
    return true;
}

static bool MatchesRowVersion(byte[]? requestVersion, byte[] entityVersion)
    => requestVersion is { Length: > 0 } candidate &&
       entityVersion is { Length: > 0 } current &&
       candidate.AsSpan().SequenceEqual(current);

static StageChecklistTemplateDto ToDto(StageChecklistTemplate template)
{
    var items = template.Items
        .OrderBy(i => i.Sequence)
        .ThenBy(i => i.Id)
        .Select(i => new StageChecklistItemDto(
            i.Id,
            i.Text,
            i.Sequence,
            i.RowVersion,
            i.UpdatedByUserId,
            i.UpdatedOn))
        .ToList();

    return new StageChecklistTemplateDto(
        template.Id,
        template.Version,
        template.StageCode,
        template.Purpose,
        template.PurposeUpdatedByUserId,
        template.PurposeUpdatedOn,
        template.UpdatedByUserId,
        template.UpdatedOn,
        template.RowVersion,
        items);
}

static async Task<StageChecklistTemplate?> EnsureChecklistTemplateAsync(
    ApplicationDbContext db,
    string version,
    string stageCode,
    string? userId,
    DateTimeOffset now,
    bool createIfMissing,
    IWorkflowChecklistProvider checklistProvider,
    CancellationToken cancellationToken)
{
    var template = await db.StageChecklistTemplates
        .Include(t => t.Items)
        .FirstOrDefaultAsync(t => t.Version == version && t.StageCode == stageCode, cancellationToken);

    if (template is not null)
    {
        return template;
    }

    if (!createIfMissing)
    {
        return null;
    }

    var stageExists = await db.StageTemplates
        .AsNoTracking()
        .AnyAsync(t => t.Version == version && t.Code == stageCode, cancellationToken);

    if (!stageExists)
    {
        return null;
    }

    template = new StageChecklistTemplate
    {
        Version = version,
        StageCode = stageCode,
        Purpose = checklistProvider.GetPurpose(version, stageCode),
        UpdatedByUserId = userId,
        UpdatedOn = now
    };

    var seededItems = checklistProvider.GetChecklist(version, stageCode)
        .Where(text => !string.IsNullOrWhiteSpace(text))
        .Select((text, index) => new StageChecklistItemTemplate
        {
            Text = text.Trim(),
            Sequence = index + 1,
            UpdatedByUserId = userId,
            UpdatedOn = now
        })
        .ToList();

    if (seededItems.Count > 0)
    {
        template.Items.AddRange(seededItems);
    }

    db.StageChecklistTemplates.Add(template);

    db.StageChecklistAudits.Add(new StageChecklistAudit
    {
        Template = template,
        Action = "TemplateCreated",
        PayloadJson = JsonSerializer.Serialize(new
        {
            template.StageCode,
            template.Version,
            template.Purpose
        }),
        PerformedByUserId = userId,
        PerformedOn = now
    });

    if (seededItems.Count > 0)
    {
        db.StageChecklistAudits.Add(new StageChecklistAudit
        {
            Template = template,
            Action = "ChecklistSeeded",
            PayloadJson = JsonSerializer.Serialize(new
            {
                template.StageCode,
                template.Version,
                Items = seededItems.Select(item => item.Text).ToArray()
            }),
            PerformedByUserId = userId,
            PerformedOn = now
        });
    }

    await db.SaveChangesAsync(cancellationToken);

    await db.Entry(template).Collection(t => t.Items).LoadAsync(cancellationToken);

    return template;
}

static string[] ResolveDevelopmentLoopbackOrigins(IConfiguration configuration)
{
    static void AddOrigin(HashSet<string> set, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            set.Add($"{uri.Scheme}://{uri.Authority}");
        }
    }

    var origins = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "https://localhost:7183"
    };

    var urls = configuration["ASPNETCORE_URLS"];
    if (!string.IsNullOrWhiteSpace(urls))
    {
        foreach (var url in urls.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            AddOrigin(origins, url);
        }
    }

    var httpsPort = configuration["ASPNETCORE_HTTPS_PORT"];
    if (!string.IsNullOrWhiteSpace(httpsPort) && int.TryParse(httpsPort, out var port) && port > 0)
    {
        AddOrigin(origins, $"https://localhost:{port}");
        AddOrigin(origins, $"https://127.0.0.1:{port}");
    }

    AddOrigin(origins, configuration["Kestrel:Endpoints:Https:Url"]);

    return origins.ToArray();
}

static string BuildConnectSrcDirective(IConfiguration configuration)
{
    return BuildDirectiveWithExtras(
        configuration,
        "Security:Csp:ConnectSrcExtra",
        "SecurityHeaders:ContentSecurityPolicy:ConnectSources",
        "'self'");
}

static string BuildImgSrcDirective(IConfiguration configuration)
{
    return BuildDirectiveWithExtras(
        configuration,
        "Security:Csp:ImgSrcExtra",
        null,
        "'self' data: blob:");
}

static string BuildStyleSrcDirective(IConfiguration configuration)
{
    return BuildDirectiveWithExtras(
        configuration,
        "Security:Csp:StyleSrcExtra",
        null,
        "'self'");
}

static string BuildFontSrcDirective(IConfiguration configuration)
{
    return BuildDirectiveWithExtras(
        configuration,
        "Security:Csp:FontSrcExtra",
        null,
        "'self' data:");
}

static string BuildDirectiveWithExtras(
    IConfiguration configuration,
    string primarySection,
    string? legacySection,
    params string[] baselineSources)
{
    // SECTION: Merge baseline sources with configured extras.
    var mergedSources = new List<string>(baselineSources);

    mergedSources.AddRange(configuration.GetSection(primarySection).Get<string[]>() ?? Array.Empty<string>());

    if (!string.IsNullOrWhiteSpace(legacySection))
    {
        mergedSources.AddRange(configuration.GetSection(legacySection).Get<string[]>() ?? Array.Empty<string>());
    }

    var normalizedSources = mergedSources
        .Select(source => source?.Trim())
        .Where(source => !string.IsNullOrWhiteSpace(source))
        .Distinct(StringComparer.Ordinal)
        .ToArray();

    return string.Join(" ", normalizedSources);
}

static bool IsProjectArchiveActor(ClaimsPrincipal principal) =>
    principal.IsInRole("Admin") || principal.IsInRole("HoD");

static IResult MapProjectModerationResult(ProjectModerationResult result) => result.Status switch
{
    ProjectModerationStatus.Success => Results.NoContent(),
    ProjectModerationStatus.NotFound => Results.NotFound(),
    ProjectModerationStatus.InvalidState => Results.Conflict(new { error = result.Error }),
    ProjectModerationStatus.ValidationFailed => Results.BadRequest(new { error = result.Error }),
    _ => Results.BadRequest()
};

app.Run();


static bool IsApiOrRealtimeRequest(HttpRequest request)
{
    // SECTION: Prevent API and SignalR authentication challenges from becoming HTML redirects.
    var path = request.Path.Value ?? string.Empty;

    return path.StartsWith("/api", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/hubs", StringComparison.OrdinalIgnoreCase);
}
