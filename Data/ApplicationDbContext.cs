using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Npgsql.EntityFrameworkCore.PostgreSQL;
using NpgsqlTypes;
using ProjectManagement.Features.MediaLibrary.Outbox;
using ProjectManagement.Areas.ProjectOfficeReports.Domain;
using ProjectManagement.Infrastructure.Data;
using ProjectManagement.Models;
using ProjectManagement.Services.Notebook;
using ProjectManagement.Models.Activities;
using ProjectManagement.Models.Execution;
using ProjectManagement.Models.Plans;
using ProjectManagement.Models.Scheduling;
using ProjectManagement.Models.Stages;
using ProjectManagement.Models.Remarks;
using ProjectManagement.Models.Notifications;
using ProjectManagement.Models.Chat;
using ProjectManagement.Helpers;
using ProjectManagement.Data.DocRepo;
using ProjectManagement.Data.Projects;
using ProjectManagement.Models.Projects;
using ProjectManagement.Models.IndustryPartners;
using ProjectManagement.Models.ItProjects;
using ProjectManagement.Models.ProjectIdeas;
using ProjectManagement.Models.ProjectBriefings;
using ProjectManagement.Models.Publications;
using ProjectManagement.Models.Usage;
using ProjectManagement.Models.Arpp;

namespace ProjectManagement.Data
{
    public class ApplicationDbContext : IdentityDbContext<ApplicationUser, IdentityRole, string>
    {
        public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options) { }

        public DbSet<Project> Projects { get; set; } = default!;
        public DbSet<ProjectCapabilityStatement> ProjectCapabilityStatements => Set<ProjectCapabilityStatement>();
        public DbSet<ProjectKeyPoint> ProjectKeyPoints => Set<ProjectKeyPoint>();
        public DbSet<ProjectTechnicalSpecificationItem> ProjectTechnicalSpecificationItems => Set<ProjectTechnicalSpecificationItem>();
        public DbSet<ProjectCategory> ProjectCategories => Set<ProjectCategory>();
        public DbSet<ProjectIpaFact> ProjectIpaFacts => Set<ProjectIpaFact>();
        public DbSet<ArppIssue> ArppIssues => Set<ArppIssue>();
        public DbSet<ArppEntry> ArppEntries => Set<ArppEntry>();
        public DbSet<ArppAttachment> ArppAttachments => Set<ArppAttachment>();
        public DbSet<ArppCfaOption> ArppCfaOptions => Set<ArppCfaOption>();
        public DbSet<ArppFundOption> ArppFundOptions => Set<ArppFundOption>();
        public DbSet<ArppDfpdsSchedule> ArppDfpdsSchedules => Set<ArppDfpdsSchedule>();
        public DbSet<ArppPublishedIssue> ArppPublishedIssues => Set<ArppPublishedIssue>();
        public DbSet<ArppPublishedEntry> ArppPublishedEntries => Set<ArppPublishedEntry>();
        public DbSet<TechnicalCategory> TechnicalCategories => Set<TechnicalCategory>();
        public DbSet<ProjectType> ProjectTypes => Set<ProjectType>();
        public DbSet<ProjectLegacyImport> ProjectLegacyImports => Set<ProjectLegacyImport>();
        public DbSet<PdfIngestionRun> PdfIngestionRuns => Set<PdfIngestionRun>();
        public DbSet<ProjectSowFact> ProjectSowFacts => Set<ProjectSowFact>();
        public DbSet<ProjectAonFact> ProjectAonFacts => Set<ProjectAonFact>();
        public DbSet<ProjectBenchmarkFact> ProjectBenchmarkFacts => Set<ProjectBenchmarkFact>();
        public DbSet<ProjectCommercialFact> ProjectCommercialFacts => Set<ProjectCommercialFact>();
        public DbSet<ProjectPncFact> ProjectPncFacts => Set<ProjectPncFact>();
        public DbSet<ProjectSupplyOrderFact> ProjectSupplyOrderFacts => Set<ProjectSupplyOrderFact>();
        public DbSet<ProjectProductionCostFact> ProjectProductionCostFacts => Set<ProjectProductionCostFact>();
        public DbSet<ProjectLppRecord> ProjectLppRecords => Set<ProjectLppRecord>();
        public DbSet<ProjectTechStatus> ProjectTechStatuses => Set<ProjectTechStatus>();
        public DbSet<ProjectBriefingDeck> ProjectBriefingDecks => Set<ProjectBriefingDeck>();
        public DbSet<ProjectBriefingDeckItem> ProjectBriefingDeckItems => Set<ProjectBriefingDeckItem>();
        public DbSet<BrochurePreset> BrochurePresets => Set<BrochurePreset>();
        public DbSet<BrochurePresetProject> BrochurePresetProjects => Set<BrochurePresetProject>();
        public DbSet<CompendiumPreset> CompendiumPresets => Set<CompendiumPreset>();
        public DbSet<CompendiumPresetSection> CompendiumPresetSections => Set<CompendiumPresetSection>();
        public DbSet<CompendiumPresetProject> CompendiumPresetProjects => Set<CompendiumPresetProject>();
        public DbSet<CompendiumPresetCoverImage> CompendiumPresetCoverImages => Set<CompendiumPresetCoverImage>();
        public DbSet<CompendiumPresetPhotoPreference> CompendiumPresetPhotoPreferences => Set<CompendiumPresetPhotoPreference>();
        public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
        public DbSet<TodoItem> TodoItems => Set<TodoItem>();
        public DbSet<NotebookItem> NotebookItems => Set<NotebookItem>();
        public DbSet<NotebookChecklistItem> NotebookChecklistItems => Set<NotebookChecklistItem>();
        public DbSet<NotebookTag> NotebookTags => Set<NotebookTag>();
        public DbSet<NotebookItemTag> NotebookItemTags => Set<NotebookItemTag>();
        public DbSet<NotebookAttachment> NotebookAttachments => Set<NotebookAttachment>();
        public DbSet<NotebookItemCollaborator> NotebookItemCollaborators => Set<NotebookItemCollaborator>();
        public DbSet<NotebookSystemItemPreference> NotebookSystemItemPreferences => Set<NotebookSystemItemPreference>();
        public DbSet<NotebookSystemItemTag> NotebookSystemItemTags => Set<NotebookSystemItemTag>();
        public DbSet<NotebookMigrationState> NotebookMigrationStates => Set<NotebookMigrationState>();
        public DbSet<ActionTaskItem> ActionTasks => Set<ActionTaskItem>();
        public DbSet<ActionSprint> ActionSprints => Set<ActionSprint>();
        public DbSet<ActionSprintAuditLog> ActionSprintAuditLogs => Set<ActionSprintAuditLog>();
        public DbSet<ActionTaskAuditLog> ActionTaskAuditLogs => Set<ActionTaskAuditLog>();
        public DbSet<ActionTaskUpdate> ActionTaskUpdates => Set<ActionTaskUpdate>();
        public DbSet<ActionTaskAttachment> ActionTaskAttachments => Set<ActionTaskAttachment>();
        public DbSet<Celebration> Celebrations => Set<Celebration>();
        public DbSet<CollageSticker> CollageStickers => Set<CollageSticker>();
        public DbSet<AuthEvent> AuthEvents => Set<AuthEvent>();
        public DbSet<DailyLoginStat> DailyLoginStats => Set<DailyLoginStat>();
        public DbSet<Event> Events => Set<Event>();
        public DbSet<StageTemplate> StageTemplates => Set<StageTemplate>();
        public DbSet<StageDependencyTemplate> StageDependencyTemplates => Set<StageDependencyTemplate>();
        public DbSet<StageChangeRequest> StageChangeRequests => Set<StageChangeRequest>();
        public DbSet<StageChangeLog> StageChangeLogs => Set<StageChangeLog>();
        public DbSet<ActualCorrectionRevision> ActualCorrectionRevisions => Set<ActualCorrectionRevision>();
        public DbSet<ActualCorrectionItem> ActualCorrectionItems => Set<ActualCorrectionItem>();
        public DbSet<StageChecklistTemplate> StageChecklistTemplates => Set<StageChecklistTemplate>();
        public DbSet<StageChecklistItemTemplate> StageChecklistItemTemplates => Set<StageChecklistItemTemplate>();
        public DbSet<StageChecklistAudit> StageChecklistAudits => Set<StageChecklistAudit>();
        public DbSet<PlanVersion> PlanVersions => Set<PlanVersion>();
        public DbSet<StagePlan> StagePlans => Set<StagePlan>();
        public DbSet<PlanApprovalLog> PlanApprovalLogs => Set<PlanApprovalLog>();
        public DbSet<ProjectPlanSnapshot> ProjectPlanSnapshots => Set<ProjectPlanSnapshot>();
        public DbSet<ProjectPlanSnapshotRow> ProjectPlanSnapshotRows => Set<ProjectPlanSnapshotRow>();
        public DbSet<ProjectManagement.Models.Plans.PlanRealignmentAudit> PlanRealignmentAudits { get; set; } = default!;
        public DbSet<ProjectStage> ProjectStages => Set<ProjectStage>();
        public DbSet<ProjectPhoto> ProjectPhotos => Set<ProjectPhoto>();
        public DbSet<ProjectVideo> ProjectVideos => Set<ProjectVideo>();
        public DbSet<ProjectTot> ProjectTots => Set<ProjectTot>();
        public DbSet<ProjectTotRequest> ProjectTotRequests => Set<ProjectTotRequest>();
        public DbSet<ProjectMetaChangeRequest> ProjectMetaChangeRequests => Set<ProjectMetaChangeRequest>();
        public DbSet<ProjectComment> ProjectComments => Set<ProjectComment>();
        public DbSet<ProjectCommentAttachment> ProjectCommentAttachments => Set<ProjectCommentAttachment>();
        public DbSet<ProjectCommentMention> ProjectCommentMentions => Set<ProjectCommentMention>();
        public DbSet<Remark> Remarks => Set<Remark>();
        public DbSet<RemarkAudit> RemarkAudits => Set<RemarkAudit>();
        public DbSet<RemarkMention> RemarkMentions => Set<RemarkMention>();
        public DbSet<Notification> Notifications => Set<Notification>();
        public DbSet<NotificationDispatch> NotificationDispatches => Set<NotificationDispatch>();
        public DbSet<UserNotificationPreference> UserNotificationPreferences => Set<UserNotificationPreference>();
        public DbSet<UserProjectMute> UserProjectMutes => Set<UserProjectMute>();
        public DbSet<ChatConversation> ChatConversations => Set<ChatConversation>();
        public DbSet<ChatParticipant> ChatParticipants => Set<ChatParticipant>();
        public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();
        public DbSet<ChatAttachment> ChatAttachments => Set<ChatAttachment>();
        public DbSet<ChatUserStatus> ChatUserStatuses => Set<ChatUserStatus>();
        public DbSet<ChatUserSetting> ChatUserSettings => Set<ChatUserSetting>();
        public DbSet<ChatMessageReaction> ChatMessageReactions => Set<ChatMessageReaction>();
        public DbSet<ChatMessageMention> ChatMessageMentions => Set<ChatMessageMention>();
        public DbSet<ProjectDocument> ProjectDocuments => Set<ProjectDocument>();
        public DbSet<ProjectDocumentRequest> ProjectDocumentRequests => Set<ProjectDocumentRequest>();
        public DbSet<ProjectDocumentText> ProjectDocumentTexts => Set<ProjectDocumentText>();
        public DbSet<ProjectScheduleSettings> ProjectScheduleSettings => Set<ProjectScheduleSettings>();
        public DbSet<ProjectPlanDuration> ProjectPlanDurations => Set<ProjectPlanDuration>();
        public DbSet<Holiday> Holidays => Set<Holiday>();
        public DbSet<UserActivityBucket> UserActivityBuckets => Set<UserActivityBucket>();
        public DbSet<UserActivityDailySummary> UserActivityDailySummaries => Set<UserActivityDailySummary>();
        public DbSet<StageShiftLog> StageShiftLogs => Set<StageShiftLog>();
        public DbSet<Status> Statuses => Set<Status>();
        public DbSet<Workflow> Workflows => Set<Workflow>();
        public DbSet<WorkflowStatus> WorkflowStatuses => Set<WorkflowStatus>();
        public DbSet<SponsoringUnit> SponsoringUnits => Set<SponsoringUnit>();
        public DbSet<LineDirectorate> LineDirectorates => Set<LineDirectorate>();
        public DbSet<ProjectAudit> ProjectAudits => Set<ProjectAudit>();
        public DbSet<VisitType> VisitTypes => Set<VisitType>();
        public DbSet<Visit> Visits => Set<Visit>();
        public DbSet<VisitPhoto> VisitPhotos => Set<VisitPhoto>();
        public DbSet<SocialMediaEventType> SocialMediaEventTypes => Set<SocialMediaEventType>();
        public DbSet<SocialMediaPlatform> SocialMediaPlatforms => Set<SocialMediaPlatform>();
        public DbSet<SocialMediaEvent> SocialMediaEvents => Set<SocialMediaEvent>();
        public DbSet<SocialMediaEventPhoto> SocialMediaEventPhotos => Set<SocialMediaEventPhoto>();
        public DbSet<TrainingType> TrainingTypes => Set<TrainingType>();
        public DbSet<Training> Trainings => Set<Training>();
        public DbSet<TrainingCounters> TrainingCounters => Set<TrainingCounters>();
        public DbSet<TrainingProject> TrainingProjects => Set<TrainingProject>();
        public DbSet<TrainingDeleteRequest> TrainingDeleteRequests => Set<TrainingDeleteRequest>();
        public DbSet<TrainingRankCategoryMap> TrainingRankCategoryMaps => Set<TrainingRankCategoryMap>();
        public DbSet<TrainingTrainee> TrainingTrainees => Set<TrainingTrainee>();
        public DbSet<ProliferationYearly> ProliferationYearlies => Set<ProliferationYearly>();
        public DbSet<ProliferationGranular> ProliferationGranularEntries => Set<ProliferationGranular>();
        public DbSet<ProliferationYearPreference> ProliferationYearPreferences => Set<ProliferationYearPreference>();
        public DbSet<IprRecord> IprRecords => Set<IprRecord>();
        public DbSet<IprAttachment> IprAttachments => Set<IprAttachment>();
        public DbSet<FfcCountry> FfcCountries => Set<FfcCountry>();
        public DbSet<FfcRecord> FfcRecords => Set<FfcRecord>();
        public DbSet<FfcProject> FfcProjects => Set<FfcProject>();
        public DbSet<FfcAttachment> FfcAttachments => Set<FfcAttachment>();
        public DbSet<ActivityType> ActivityTypes => Set<ActivityType>();
        public DbSet<Activity> Activities => Set<Activity>();
        public DbSet<ActivityAttachment> ActivityAttachments => Set<ActivityAttachment>();
        public DbSet<ActivityDeleteRequest> ActivityDeleteRequests => Set<ActivityDeleteRequest>();
        public DbSet<PrismMediaOutboxMessage> PrismMediaOutboxMessages => Set<PrismMediaOutboxMessage>();
        public DbSet<IndustryPartner> IndustryPartners => Set<IndustryPartner>();
        public DbSet<IndustryPartnerContact> IndustryPartnerContacts => Set<IndustryPartnerContact>();
        public DbSet<IndustryPartnerAttachment> IndustryPartnerAttachments => Set<IndustryPartnerAttachment>();
        public DbSet<IndustryPartnerProject> IndustryPartnerProjects => Set<IndustryPartnerProject>();
        public DbSet<Document> Documents => Set<Document>();
        public DbSet<DocRepoExternalLink> DocRepoExternalLinks => Set<DocRepoExternalLink>();
        public DbSet<Tag> Tags => Set<Tag>();
        public DbSet<DocumentTag> DocumentTags => Set<DocumentTag>();
        public DbSet<DocumentText> DocumentTexts => Set<DocumentText>();
        public DbSet<DocumentDeleteRequest> DocumentDeleteRequests => Set<DocumentDeleteRequest>();
        public DbSet<DocRepoAudit> DocRepoAudits => Set<DocRepoAudit>();
        public DbSet<OfficeCategory> OfficeCategories => Set<OfficeCategory>();
        public DbSet<DocumentCategory> DocumentCategories => Set<DocumentCategory>();
        public DbSet<DocRepoFavourite> DocRepoFavourites => Set<DocRepoFavourite>();
        public DbSet<DocRepoAotsView> DocRepoAotsViews => Set<DocRepoAotsView>();
        public DbSet<ProjectIdea> ProjectIdeas => Set<ProjectIdea>();
        public DbSet<ProjectIdeaComment> ProjectIdeaComments => Set<ProjectIdeaComment>();
        public DbSet<ProjectIdeaNote> ProjectIdeaNotes => Set<ProjectIdeaNote>();
        public DbSet<ProjectIdeaDocument> ProjectIdeaDocuments => Set<ProjectIdeaDocument>();
        public DbSet<ItProject> ItProjects => Set<ItProject>();
        public DbSet<ItProjectStage> ItProjectStages => Set<ItProjectStage>();
        public DbSet<ItProjectFinancialYear> ItProjectFinancialYears => Set<ItProjectFinancialYear>();
        public DbSet<ItProjectRemark> ItProjectRemarks => Set<ItProjectRemark>();
        public DbSet<ItProjectRemarkAudit> ItProjectRemarkAudits => Set<ItProjectRemarkAudit>();
        public DbSet<ItProjectAttachment> ItProjectAttachments => Set<ItProjectAttachment>();

        // SECTION: PostgreSQL text search helpers
        public static string TsHeadline(string config, string text, NpgsqlTsQuery query, string options) => throw new NotSupportedException();

        /// <summary>Whether a document's own text matches, from the stored vector (weight D).</summary>
        public static bool DocRepoBodyMatches(NpgsqlTsVector vector, NpgsqlTsQuery query) => throw new NotSupportedException();

        /// <summary>The part of a document's text to take a search snippet from.</summary>
        public static string DocRepoSnippetSource(string text, string term, NpgsqlTsQuery query) => throw new NotSupportedException();

        public static float? TsRankCd(NpgsqlTsVector vector, NpgsqlTsQuery query) => throw new NotSupportedException();

        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);

            var systemUserCreatedUtc = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            // PostgreSQL search functions use provider-specific parameter types.
            // Other relational providers must not try to map those types.
            if (Database.IsNpgsql())
            {
                builder
                    .HasDbFunction(typeof(ApplicationDbContext).GetMethod(nameof(TsHeadline))!)
                    .HasName("ts_headline");

                builder
                    .HasDbFunction(typeof(ApplicationDbContext).GetMethod(nameof(DocRepoBodyMatches))!)
                    .HasName("docrepo_body_matches");

                builder
                    .HasDbFunction(typeof(ApplicationDbContext).GetMethod(nameof(DocRepoSnippetSource))!)
                    .HasName("docrepo_snippet_source");

                builder
                    .HasDbFunction(typeof(ApplicationDbContext).GetMethod(nameof(TsRankCd))!)
                    .HasName("ts_rank_cd");
            }

            builder.Entity<ApplicationUser>()
                .Property(x => x.ComdtOfficerWorkloadOrderJson)
                .HasMaxLength(8000);

            builder.Entity<ApplicationUser>()
                .Property(x => x.DeletionPreviousStateJson)
                .HasMaxLength(2000);

            builder.Entity<ApplicationUser>()
                .Property(x => x.AccountKind)
                .HasDefaultValue(UserAccountKind.Human);

            builder.Entity<ApplicationUser>()
                .HasIndex(x => x.AccountKind);

            builder.Entity<ApplicationUser>()
                .ToTable(table => table.HasCheckConstraint(
                    "CK_AspNetUsers_AccountKind",
                    "\"AccountKind\" IN (1, 2, 3)"));

            builder.Entity<ApplicationUser>().HasData(
                new ApplicationUser
                {
                    Id = "system",
                    UserName = "system",
                    NormalizedUserName = "SYSTEM",
                    Email = "system@example.local",
                    NormalizedEmail = "SYSTEM@EXAMPLE.LOCAL",
                    EmailConfirmed = true,
                    MustChangePassword = false,
                    FullName = "System Account",
                    Rank = "System",
                    LastLoginUtc = null,
                    LoginCount = 0,
                    CreatedUtc = systemUserCreatedUtc,
                    AccountKind = UserAccountKind.Service,
                    IsDisabled = false,
                    DisabledUtc = null,
                    DisabledByUserId = null,
                    PendingDeletion = false,
                    DeletionRequestedUtc = null,
                    DeletionRequestedByUserId = null,
                    DeletionPreviousStateJson = null,
                    ShowCelebrationsInCalendar = true,
                    SecurityStamp = "c3f1e44d-21c7-4cd1-8d3a-2212333e2ef2",
                    ConcurrencyStamp = "bb6d6cb5-52dd-432c-95d4-6b6a92d6a0d3",
                    LockoutEnabled = false,
                    LockoutEnd = null,
                    TwoFactorEnabled = false,
                    AccessFailedCount = 0,
                    PhoneNumberConfirmed = false
                });



            // SECTION: My Notebook module
            builder.Entity<NotebookItem>(entity =>
            {
                entity.HasIndex(x => new { x.OwnerId, x.Status, x.Type });
                entity.HasIndex(x => new { x.OwnerId, x.IsPinned, x.UpdatedAtUtc });
                entity.HasIndex(x => new { x.OwnerId, x.IsPinned, x.SortOrder });
                entity.HasIndex(x => new { x.OwnerId, x.ReminderAtUtc });
                entity.HasIndex(x => new { x.OwnerId, x.LegacyTodoItemId })
                    .IsUnique()
                    .HasFilter("\"LegacyTodoItemId\" IS NOT NULL");
                entity.HasIndex(x => new { x.OwnerId, x.ClientRequestId }).IsUnique().HasFilter("\"ClientRequestId\" IS NOT NULL");
                entity.HasIndex(x => x.DeletedAtUtc);
                entity.Property(x => x.Type).HasConversion<byte>();
                entity.Property(x => x.Status).HasConversion<byte>();
                entity.Property(x => x.Priority).HasConversion<byte>();
                entity.Property(x => x.Version).IsConcurrencyToken();
                entity.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<NotebookChecklistItem>(entity =>
            {
                entity.HasIndex(x => new { x.NotebookItemId, x.SortOrder });
                entity.Property(x => x.Text).HasMaxLength(NotebookLimits.ChecklistTextMaxLength);
                entity.HasOne(x => x.NotebookItem).WithMany(x => x.ChecklistItems).HasForeignKey(x => x.NotebookItemId).OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<NotebookTag>(entity =>
            {
                entity.HasIndex(x => new { x.OwnerId, x.NormalizedName }).IsUnique();
                entity.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<NotebookItemTag>(entity =>
            {
                entity.HasKey(x => new { x.NotebookItemId, x.NotebookTagId });
                entity.HasOne(x => x.NotebookItem).WithMany(x => x.Tags).HasForeignKey(x => x.NotebookItemId).OnDelete(DeleteBehavior.Cascade);
                entity.HasOne(x => x.NotebookTag).WithMany(x => x.Items).HasForeignKey(x => x.NotebookTagId).OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<NotebookAttachment>(entity =>
            {
                entity.HasIndex(x => x.NotebookItemId);
                entity.HasOne(x => x.NotebookItem).WithMany(x => x.Attachments).HasForeignKey(x => x.NotebookItemId).OnDelete(DeleteBehavior.Cascade);
                entity.HasOne(x => x.UploadedBy).WithMany().HasForeignKey(x => x.UploadedById).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<NotebookItemCollaborator>(entity =>
            {
                entity.HasKey(x => new { x.NotebookItemId, x.UserId });
                entity.HasIndex(x => x.UserId);
                entity.HasIndex(x => new { x.UserId, x.Role });
                entity.Property(x => x.UserId).HasMaxLength(450);
                entity.Property(x => x.AddedByUserId).HasMaxLength(450);
                entity.HasOne(x => x.NotebookItem).WithMany(x => x.Collaborators).HasForeignKey(x => x.NotebookItemId).OnDelete(DeleteBehavior.Cascade);
                entity.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
                entity.HasOne(x => x.AddedByUser).WithMany().HasForeignKey(x => x.AddedByUserId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<NotebookMigrationState>(entity =>
            {
                entity.HasKey(x => new { x.UserId, x.MigrationKey });
                entity.Property(x => x.UserId).HasMaxLength(450);
                entity.Property(x => x.MigrationKey).HasMaxLength(80);
                entity.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<NotebookSystemItemPreference>(entity =>
            {
                entity.ToTable("NotebookSystemItemPreferences", table =>
                    table.HasCheckConstraint(
                        "CK_NotebookSystemItemPreferences_HomePosition",
                        "\"HomePosition\" >= 0"));
                entity.HasIndex(x => new { x.UserId, x.SystemItemKey }).IsUnique();
                entity.Property(x => x.UserId).HasMaxLength(450);
                entity.Property(x => x.SystemItemKey).HasMaxLength(80);
                entity.Property(x => x.ColorKey).HasMaxLength(24);
                entity.Property(x => x.Version).IsConcurrencyToken();
                entity.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<NotebookSystemItemTag>(entity =>
            {
                entity.HasKey(x => new { x.PreferenceId, x.NotebookTagId });
                entity.HasIndex(x => x.NotebookTagId);
                entity.HasOne(x => x.Preference).WithMany(x => x.Tags).HasForeignKey(x => x.PreferenceId).OnDelete(DeleteBehavior.Cascade);
                entity.HasOne(x => x.NotebookTag).WithMany(x => x.SystemItems).HasForeignKey(x => x.NotebookTagId).OnDelete(DeleteBehavior.Cascade);
            });

            // SECTION: IT projects module (docs/ux/it-projects.md). Separate from Projects on purpose.
            builder.Entity<ItProject>(e =>
            {
                e.ToTable("ItProjects");
                e.Property(x => x.Module).IsRequired().HasMaxLength(ItProjectModules.CodeMaxLength).HasDefaultValue(ItProjectModules.It);
                e.Property(x => x.ProjectOfficerUserId).HasMaxLength(450);
                e.HasIndex(x => new { x.Module, x.FinancialYearStart });
                e.HasIndex(x => x.ProjectOfficerUserId);
                e.Property(x => x.Title).IsRequired().HasMaxLength(200);
                e.Property(x => x.PppReferenceNumber).IsRequired().HasMaxLength(100);
                e.Property(x => x.Description).IsRequired();
                e.Property(x => x.CreatedByUserId).IsRequired().HasMaxLength(450);
                e.Property(x => x.UpdatedByUserId).HasMaxLength(450);
                e.Property(x => x.DroppedReason).HasMaxLength(500);
                e.Property(x => x.DroppedByUserId).HasMaxLength(450);
                e.Property(x => x.DeletedByUserId).HasMaxLength(450);
                ConfigureRowVersion(e);
                e.HasIndex(x => x.FinancialYearStart);
                e.HasIndex(x => x.IsDeleted);
                e.HasIndex(x => x.UpdatedAtUtc);
                e.HasMany(x => x.Stages).WithOne(x => x.ItProject).HasForeignKey(x => x.ItProjectId).OnDelete(DeleteBehavior.Cascade);
                e.HasMany(x => x.FinancialYears).WithOne(x => x.ItProject).HasForeignKey(x => x.ItProjectId).OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ItProjectFinancialYear>(e =>
            {
                e.ToTable("ItProjectFinancialYears");
                e.Property(x => x.PppReferenceNumber).HasMaxLength(ItProjectFinancialYear.ReferenceMaxLength);
                e.Property(x => x.TypeOverride).HasConversion<string>().HasMaxLength(32);
                e.Property(x => x.UpdatedByUserId).IsRequired().HasMaxLength(450);
                e.HasIndex(x => new { x.ItProjectId, x.FinancialYearStart }).IsUnique();
            });

            builder.Entity<ItProjectStage>(e =>
            {
                e.ToTable("ItProjectStages");
                e.Property(x => x.StageCode).IsRequired().HasMaxLength(8);
                e.Property(x => x.CostLakhs).HasPrecision(14, 2);
                e.HasIndex(x => new { x.ItProjectId, x.StageCode }).IsUnique();
                e.HasIndex(x => new { x.ItProjectId, x.SortOrder });
            });

            builder.Entity<ItProjectRemark>(e =>
            {
                e.ToTable("ItProjectRemarks");
                e.Property(x => x.AuthorUserId).IsRequired().HasMaxLength(450);
                e.Property(x => x.AuthorRole).IsRequired().HasMaxLength(32);
                e.Property(x => x.Body).IsRequired().HasMaxLength(ItProjectRemark.BodyMaxLength);
                e.Property(x => x.StageCode).HasMaxLength(8);
                e.Property(x => x.DeletedByUserId).HasMaxLength(450);
                ConfigureRowVersion(e);
                e.HasIndex(x => new { x.ItProjectId, x.IsDeleted, x.EventDate, x.CreatedAtUtc })
                    .HasDatabaseName("IX_ItProjectRemarks_Project_Deleted_EventDate_Created");
                e.HasOne(x => x.ItProject).WithMany().HasForeignKey(x => x.ItProjectId).OnDelete(DeleteBehavior.Cascade);
                e.HasMany(x => x.AuditEntries).WithOne(x => x.Remark).HasForeignKey(x => x.RemarkId).OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ItProjectRemarkAudit>(e =>
            {
                e.ToTable("ItProjectRemarkAudits");
                e.Property(x => x.ActorUserId).IsRequired().HasMaxLength(450);
                e.Property(x => x.ActorRole).HasMaxLength(32);
                e.Property(x => x.SnapshotBody).IsRequired().HasMaxLength(ItProjectRemark.BodyMaxLength);
                e.Property(x => x.SnapshotStageCode).HasMaxLength(8);
                e.HasIndex(x => new { x.RemarkId, x.ActionAtUtc });
            });

            builder.Entity<ItProjectAttachment>(e =>
            {
                e.ToTable("ItProjectAttachments");
                e.Property(x => x.OriginalFileName).IsRequired().HasMaxLength(ItProjectAttachment.FileNameMaxLength);
                e.Property(x => x.StorageKey).IsRequired().HasMaxLength(260);
                e.Property(x => x.ContentType).IsRequired().HasMaxLength(128);
                e.Property(x => x.UploadedByUserId).IsRequired().HasMaxLength(450);
                e.Property(x => x.DeletedByUserId).HasMaxLength(450);
                e.HasIndex(x => new { x.ItProjectId, x.IsDeleted, x.UploadedAtUtc })
                    .HasDatabaseName("IX_ItProjectAttachments_Project_Deleted_Uploaded");
                e.HasOne(x => x.ItProject).WithMany().HasForeignKey(x => x.ItProjectId).OnDelete(DeleteBehavior.Cascade);
            });

            // SECTION: Project Ideas module
            builder.Entity<ProjectIdea>(e =>
            {
                e.Property(x => x.DeletedByUserId).HasMaxLength(450);
                e.Property(x => x.DeleteReason).HasMaxLength(1000);
                ConfigureRowVersion(e);
                e.HasIndex(x => x.Status);
                e.HasIndex(x => x.AssignedProjectOfficerUserId);
                e.HasIndex(x => x.AssignedHodUserId);
                e.HasIndex(x => x.CreatedAt);
                e.HasIndex(x => x.UpdatedAt);
                e.HasIndex(x => x.IsDeleted);
                e.HasIndex(x => new { x.IsDeleted, x.DeletedAt })
                    .HasDatabaseName("IX_ProjectIdeas_Deleted_DeletedAt")
                    .IsDescending(false, true);
                e.HasOne(x => x.AssignedProjectOfficerUser).WithMany().HasForeignKey(x => x.AssignedProjectOfficerUserId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.AssignedHodUser).WithMany().HasForeignKey(x => x.AssignedHodUserId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.CreatedByUser).WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<ProjectIdeaComment>(e =>
            {
                e.Property(x => x.CommentType)
                    .IsRequired()
                    .HasMaxLength(32)
                    .HasDefaultValue(ProjectIdeaCommentTypes.General);
                e.Property(x => x.CreatedByRole).HasMaxLength(64);
                e.Property(x => x.StatusSnapshot).HasMaxLength(32);
                e.Property(x => x.EditedByUserId).HasMaxLength(450);
                e.Property(x => x.DeletedByUserId).HasMaxLength(450);
                ConfigureRowVersion(e);
                e.HasIndex(x => x.IsDeleted);
                e.HasIndex(x => new { x.ProjectIdeaId, x.IsDeleted, x.CommentType, x.CreatedAt })
                    .HasDatabaseName("IX_ProjectIdeaComments_IdeaId_Deleted_Type_CreatedAt")
                    .IsDescending(false, false, false, true);
                e.HasOne(x => x.ProjectIdea).WithMany(x => x.Comments).HasForeignKey(x => x.ProjectIdeaId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne(x => x.CreatedByUser).WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<ProjectIdeaNote>(e =>
            {
                e.HasIndex(x => x.IsDeleted);
                e.HasOne(x => x.ProjectIdea).WithMany(x => x.Notes).HasForeignKey(x => x.ProjectIdeaId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne(x => x.CreatedByUser).WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<ProjectIdeaDocument>(e =>
            {
                e.HasIndex(x => x.IsDeleted);
                e.HasOne(x => x.ProjectIdea).WithMany(x => x.Documents).HasForeignKey(x => x.ProjectIdeaId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne(x => x.UploadedByUser).WithMany().HasForeignKey(x => x.UploadedByUserId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<OfficeCategory>(e =>
            {
                e.Property(x => x.Name).HasMaxLength(120).IsRequired();
                e.Property(x => x.SortOrder).HasDefaultValue(100);
                e.Property(x => x.IsActive).HasDefaultValue(true);
                e.HasIndex(x => x.Name).IsUnique();
                // Row version for the list pages (DocRepoListService): PostgreSQL's built-in xmin
                // system column, so no column is added and no migration is needed.
                if (Database.IsNpgsql())
                {
                    e.Property<uint>("xmin").IsRowVersion();
                }
            });

            builder.Entity<DocumentCategory>(e =>
            {
                e.Property(x => x.Name).HasMaxLength(120).IsRequired();
                e.Property(x => x.SortOrder).HasDefaultValue(100);
                e.Property(x => x.IsActive).HasDefaultValue(true);
                e.HasIndex(x => x.Name).IsUnique();
                // Row version for the list pages (DocRepoListService): PostgreSQL's built-in xmin
                // system column, so no column is added and no migration is needed.
                if (Database.IsNpgsql())
                {
                    e.Property<uint>("xmin").IsRowVersion();
                }
            });

            builder.Entity<Tag>(e =>
            {
                e.Property(x => x.Name).HasMaxLength(64).IsRequired();
                e.Property(x => x.NormalizedName).HasMaxLength(64).IsRequired();
                e.HasIndex(x => x.Name).IsUnique();
                e.HasIndex(x => x.NormalizedName).IsUnique();
            });

            builder.Entity<DocumentTag>(e =>
            {
                e.HasKey(x => new { x.DocumentId, x.TagId });
                e.HasOne(x => x.Document)
                    .WithMany(x => x.DocumentTags)
                    .HasForeignKey(x => x.DocumentId)
                    .OnDelete(DeleteBehavior.Cascade);
                e.HasOne(x => x.Tag)
                    .WithMany(x => x.DocumentTags)
                    .HasForeignKey(x => x.TagId)
                    .OnDelete(DeleteBehavior.Cascade);

                e.HasIndex(x => new { x.TagId, x.DocumentId });
            });

            builder.Entity<Document>(e =>
            {
                e.Property(x => x.Subject).HasMaxLength(256).IsRequired();
                e.Property(x => x.ReceivedFrom).HasMaxLength(256);
                e.Property(x => x.OriginalFileName).HasMaxLength(260).IsRequired();
                e.Property(x => x.StoragePath).HasMaxLength(260).IsRequired();
                e.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
                e.Property(x => x.MimeType).HasMaxLength(64).HasDefaultValue("application/pdf").IsRequired();
                e.Property(x => x.CreatedByUserId).HasMaxLength(64).IsRequired();
                e.Property(x => x.UpdatedByUserId).HasMaxLength(64);
                e.Property(x => x.DocumentDate).HasColumnType("date");
                e.Property(x => x.IsActive).HasDefaultValue(true);
                // SECTION: Document ingestion configuration
                e.Property(x => x.IsExternal).HasDefaultValue(false);
                // SECTION: Document soft delete configuration
                e.Property(x => x.IsDeleted).HasDefaultValue(false);
                e.Property(x => x.DeletedByUserId).HasMaxLength(64);
                e.Property(x => x.DeleteReason).HasMaxLength(512);
                e.Property(x => x.OcrStatus).HasDefaultValue(DocOcrStatus.None);
                e.Property(x => x.OcrFailureReason).HasMaxLength(1024);
                // SECTION: PostgreSQL full-text search configuration
                if (Database.IsNpgsql())
                {
                    e.Property(x => x.SearchVector).HasColumnType("tsvector");
                }
                else
                {
                    e.Ignore(x => x.SearchVector);
                }
                e.Property(x => x.IsAots).HasDefaultValue(false);
                e.HasIndex(x => new { x.OfficeCategoryId, x.DocumentCategoryId });
                e.HasIndex(x => x.Sha256).IsUnique();
                e.HasIndex(x => x.Subject);
                e.HasIndex(x => x.ReceivedFrom);
                e.HasIndex(x => x.DocumentDate);
                e.HasIndex(x => x.IsDeleted);
                e.HasMany(x => x.ExternalLinks)
                    .WithOne(x => x.Document)
                    .HasForeignKey(x => x.DocumentId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<DocRepoExternalLink>(e =>
            {
                e.ToTable("DocRepoExternalLinks");
                e.HasKey(x => x.Id);
                e.Property(x => x.SourceModule).HasMaxLength(64).IsRequired();
                e.Property(x => x.SourceItemId).HasMaxLength(128).IsRequired();
                e.HasIndex(x => new { x.SourceModule, x.SourceItemId });
            });

            builder.Entity<DocumentText>(e =>
            {
                e.ToTable("DocRepoDocumentTexts");
                e.HasKey(x => x.DocumentId);
                e.Property(x => x.OcrText).HasColumnType("text");
                e.Property(x => x.UpdatedAtUtc)
                    .HasColumnType("timestamp without time zone")
                    .HasDefaultValueSql("now() at time zone 'utc'");
                e.HasOne(x => x.Document)
                    .WithOne(x => x.DocumentText)
                    .HasForeignKey<DocumentText>(x => x.DocumentId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<DocumentDeleteRequest>(e =>
            {
                e.Property(x => x.Reason).HasMaxLength(512);
                e.HasIndex(x => new { x.DocumentId, x.ApprovedAtUtc })
                    .HasDatabaseName("IX_DeleteReq_Doc_PendingFirst");
                e.HasOne(x => x.Document)
                    .WithMany()
                    .HasForeignKey(x => x.DocumentId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<DocRepoAudit>(e =>
            {
                e.Property(x => x.EventType).HasMaxLength(64);
                e.Property(x => x.ActorUserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.DetailsJson).HasColumnType("jsonb");
                e.HasIndex(x => new { x.DocumentId, x.OccurredAtUtc });
            });

            // SECTION: Document repository favourites
            builder.Entity<DocRepoFavourite>(e =>
            {
                e.Property(x => x.UserId).HasMaxLength(64).IsRequired();
                e.Property(x => x.CreatedAtUtc).IsRequired();
                e.HasIndex(x => new { x.UserId, x.DocumentId }).IsUnique();
                e.HasOne(x => x.Document)
                    .WithMany()
                    .HasForeignKey(x => x.DocumentId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            // SECTION: Document repository AOTS views
            builder.Entity<DocRepoAotsView>(e =>
            {
                e.ToTable("DocRepoAotsViews");
                e.Property(x => x.UserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.FirstViewedAtUtc).IsRequired();
                e.HasIndex(x => x.DocumentId);
                e.HasIndex(x => x.UserId);
                e.HasIndex(x => new { x.DocumentId, x.UserId }).IsUnique();
                e.HasOne(x => x.Document)
                    .WithMany()
                    .HasForeignKey(x => x.DocumentId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            // SECTION: Shared capability brochure presets
            builder.Entity<BrochurePreset>(entity =>
            {
                entity.ToTable("BrochurePresets");
                entity.Property(preset => preset.Name).HasMaxLength(120).IsRequired();
                entity.Property(preset => preset.NormalizedName).HasMaxLength(120).IsRequired();
                entity.Property(preset => preset.Description).HasMaxLength(500);
                entity.Property(preset => preset.Title).HasMaxLength(120).IsRequired();
                entity.Property(preset => preset.Subtitle).HasMaxLength(160).IsRequired();
                entity.Property(preset => preset.Edition).HasMaxLength(80).IsRequired();
                entity.Property(preset => preset.Strapline).HasMaxLength(180).IsRequired();
                entity.Property(preset => preset.FrontCoverKicker).HasMaxLength(120);
                entity.Property(preset => preset.FrontCoverDescriptor).HasMaxLength(160);
                entity.Property(preset => preset.BackCoverKicker).HasMaxLength(120);
                entity.Property(preset => preset.BackCoverStrapline).HasMaxLength(180);
                entity.Property(preset => preset.BackCoverEdition).HasMaxLength(80);
                entity.Property(preset => preset.ShowFrontCoverKicker).HasDefaultValue(true).IsRequired();
                entity.Property(preset => preset.ShowFrontCoverDescriptor).HasDefaultValue(true).IsRequired();
                entity.Property(preset => preset.ShowFrontCoverTitle).HasDefaultValue(true).IsRequired();
                entity.Property(preset => preset.ShowFrontCoverSubtitle).HasDefaultValue(true).IsRequired();
                entity.Property(preset => preset.ShowFrontCoverEdition).HasDefaultValue(true).IsRequired();
                entity.Property(preset => preset.ShowFrontCoverStrapline).HasDefaultValue(true).IsRequired();
                entity.Property(preset => preset.ShowBackCoverKicker).HasDefaultValue(true).IsRequired();
                entity.Property(preset => preset.ShowBackCoverStrapline).HasDefaultValue(true).IsRequired();
                entity.Property(preset => preset.ShowBackCoverEdition).HasDefaultValue(true).IsRequired();
                entity.Property(preset => preset.CoverStyle).HasMaxLength(32).IsRequired();
                entity.Property(preset => preset.InstitutionalCoverArtwork).HasMaxLength(48).IsRequired();
                entity.Property(preset => preset.NarrativeSource).HasMaxLength(32).IsRequired();
                entity.Property(preset => preset.NarrativeAlignment).HasMaxLength(24).HasDefaultValue("Left").IsRequired();
                entity.Property(preset => preset.PublicationProfile).HasMaxLength(32).IsRequired();
                entity.Property(preset => preset.IntroductionTitle).HasMaxLength(120);
                entity.Property(preset => preset.IntroductionText).HasMaxLength(3000);
                entity.Property(preset => preset.PrintIntroText).HasMaxLength(5000);
                entity.Property(preset => preset.PrintFutureText).HasMaxLength(3500);
                entity.Property(preset => preset.PrintProcurementText).HasMaxLength(3500);
                entity.Property(preset => preset.PrintProcurementHeading).HasMaxLength(120);
                entity.Property(preset => preset.PrintContactsHeading).HasMaxLength(120);
                entity.Property(preset => preset.PrintDevelopingAgencyHeading).HasMaxLength(120);
                entity.Property(preset => preset.PrintManufacturingAgencyHeading).HasMaxLength(120);
                entity.Property(preset => preset.PrintVisionaryHeading).HasMaxLength(160);
                entity.Property(preset => preset.PrintNewSimulatorsHeading).HasMaxLength(120);
                entity.Property(preset => preset.PrintCentreStatement).HasMaxLength(1200);
                entity.Property(preset => preset.PrintDevelopingAgencyText).HasMaxLength(1800);
                entity.Property(preset => preset.PrintManufacturingAgencyText).HasMaxLength(1200);
                entity.Property(preset => preset.PrintVisionaryText).HasMaxLength(4500);
                entity.Property(preset => preset.PrintNewSimulatorsText).HasMaxLength(1800);
                entity.Property(preset => preset.HandlingMarking).HasMaxLength(80);
                entity.Property(preset => preset.CreatedByUserId).HasMaxLength(450).IsRequired();
                entity.Property(preset => preset.LastModifiedByUserId).HasMaxLength(450).IsRequired();
                entity.Property(preset => preset.SettingsSchemaVersion).HasDefaultValue(5).IsRequired();
                entity.Property(preset => preset.IsActive).HasDefaultValue(true).IsRequired();
                ConfigureRowVersion(entity);

                entity.HasIndex(preset => preset.NormalizedName)
                    .HasDatabaseName("UX_BrochurePresets_NormalizedName")
                    .IsUnique();
                entity.HasIndex(preset => preset.UpdatedAtUtc)
                    .HasDatabaseName("IX_BrochurePresets_UpdatedAtUtc");
                entity.HasIndex(preset => preset.IsActive)
                    .HasDatabaseName("IX_BrochurePresets_IsActive");

                entity.HasOne(preset => preset.CreatedByUser)
                    .WithMany()
                    .HasForeignKey(preset => preset.CreatedByUserId)
                    .OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(preset => preset.LastModifiedByUser)
                    .WithMany()
                    .HasForeignKey(preset => preset.LastModifiedByUserId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<BrochurePresetProject>(entity =>
            {
                entity.ToTable("BrochurePresetProjects");
                entity.Property(item => item.ProjectNameSnapshot).HasMaxLength(160).IsRequired();
                entity.Property(item => item.ImageMode).HasMaxLength(32).IsRequired();
                entity.HasIndex(item => new { item.PresetId, item.SortOrder })
                    .HasDatabaseName("UX_BrochurePresetProjects_Preset_SortOrder")
                    .IsUnique();
                entity.HasIndex(item => new { item.PresetId, item.ProjectId })
                    .HasDatabaseName("UX_BrochurePresetProjects_Preset_Project")
                    .IsUnique();
                entity.HasIndex(item => item.ProjectId)
                    .HasDatabaseName("IX_BrochurePresetProjects_ProjectId");

                entity.HasOne(item => item.Preset)
                    .WithMany(preset => preset.Projects)
                    .HasForeignKey(item => item.PresetId)
                    .OnDelete(DeleteBehavior.Cascade);
                entity.HasOne(item => item.Project)
                    .WithMany()
                    .HasForeignKey(item => item.ProjectId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            // SECTION: Shared Simulators Compendium presets
            builder.Entity<CompendiumPreset>(entity =>
            {
                entity.ToTable("CompendiumPresets");
                entity.Property(preset => preset.Name).HasMaxLength(120).IsRequired();
                entity.Property(preset => preset.NormalizedName).HasMaxLength(120).IsRequired();
                entity.Property(preset => preset.Description).HasMaxLength(500);
                entity.Property(preset => preset.Title).HasMaxLength(120).IsRequired();
                entity.Property(preset => preset.Subtitle).HasMaxLength(160).IsRequired();
                entity.Property(preset => preset.Edition).HasMaxLength(80).IsRequired();
                entity.Property(preset => preset.HandlingMarking).HasMaxLength(80);
                entity.Property(preset => preset.CoverImageMode).HasMaxLength(32).HasDefaultValue("Automatic").IsRequired();
                entity.Property(preset => preset.NarrativeSource).HasMaxLength(32).HasDefaultValue("ProjectBrief").IsRequired();
                entity.Property(preset => preset.GroupingMode).HasMaxLength(32).HasDefaultValue("TechnicalCategory").IsRequired();
                entity.Property(preset => preset.SortMode).HasMaxLength(32).HasDefaultValue("Manual").IsRequired();
                entity.Property(preset => preset.CoverFocalX).HasDefaultValue(.5d).IsRequired();
                entity.Property(preset => preset.CoverFocalY).HasDefaultValue(.5d).IsRequired();
                entity.Property(preset => preset.FrontCoverTemplate).HasMaxLength(32).HasDefaultValue("InstitutionalHero").IsRequired();
                entity.Property(preset => preset.BackCoverTemplate).HasMaxLength(32).HasDefaultValue("MinimalInstitutional").IsRequired();
                entity.Property(preset => preset.PublicationTheme).HasMaxLength(32).HasDefaultValue("InstitutionalGreen").IsRequired();
                entity.Property(preset => preset.CoverBackgroundTreatment).HasMaxLength(32).HasDefaultValue("Solid").IsRequired();
                entity.Property(preset => preset.FrontCoverTitle).HasMaxLength(120);
                entity.Property(preset => preset.FrontCoverSubtitle).HasMaxLength(160);
                entity.Property(preset => preset.FrontCoverEdition).HasMaxLength(80);
                entity.Property(preset => preset.FrontCoverEyebrow).HasMaxLength(80);
                entity.Property(preset => preset.BackCoverTitle).HasMaxLength(120);
                entity.Property(preset => preset.BackCoverSubtitle).HasMaxLength(160);
                entity.Property(preset => preset.BackCoverEdition).HasMaxLength(80);
                entity.Property(preset => preset.BackCoverEyebrow).HasMaxLength(80);
                entity.Property(preset => preset.ShowFrontTitle).HasDefaultValue(true).IsRequired();
                entity.Property(preset => preset.ShowFrontSubtitle).HasDefaultValue(true).IsRequired();
                entity.Property(preset => preset.ShowFrontEdition).HasDefaultValue(true).IsRequired();
                entity.Property(preset => preset.ShowFrontLeftLogo).HasDefaultValue(true).IsRequired();
                entity.Property(preset => preset.ShowFrontRightLogo).HasDefaultValue(true).IsRequired();
                entity.Property(preset => preset.FrontLogoPlacement).HasMaxLength(24).HasDefaultValue("TopCorners").IsRequired();
                entity.Property(preset => preset.ShowBackTitle).HasDefaultValue(true).IsRequired();
                entity.Property(preset => preset.ShowBackSubtitle).HasDefaultValue(true).IsRequired();
                entity.Property(preset => preset.ShowBackEdition).HasDefaultValue(true).IsRequired();
                entity.Property(preset => preset.ShowBackLeftLogo).HasDefaultValue(true).IsRequired();
                entity.Property(preset => preset.ShowBackRightLogo).HasDefaultValue(true).IsRequired();
                entity.Property(preset => preset.BackLogoPlacement).HasMaxLength(24).HasDefaultValue("TopCorners").IsRequired();
                entity.Property(preset => preset.CreatedByUserId).HasMaxLength(450).IsRequired();
                entity.Property(preset => preset.LastModifiedByUserId).HasMaxLength(450).IsRequired();
                entity.Property(preset => preset.DefaultNarrativeAlignment).HasMaxLength(24).HasDefaultValue("Left").IsRequired();
                entity.Property(preset => preset.DefaultDossierLayout).HasMaxLength(32).HasDefaultValue("Automatic").IsRequired();
                entity.Property(preset => preset.DefaultBalancedTextFlowMode).HasMaxLength(32).HasDefaultValue("FlowBelowImage").IsRequired();
                entity.Property(preset => preset.DefaultImageFitMode).HasMaxLength(16).HasDefaultValue("Fill").IsRequired();
                entity.Property(preset => preset.ProjectParticularsStyle).HasMaxLength(24).HasDefaultValue("Panel").IsRequired();
                entity.Property(preset => preset.SettingsSchemaVersion).HasDefaultValue(13).IsRequired();
                entity.Property(preset => preset.IsActive).HasDefaultValue(true).IsRequired();
                ConfigureRowVersion(entity);
                entity.HasIndex(preset => preset.NormalizedName).HasDatabaseName("UX_CompendiumPresets_NormalizedName").IsUnique();
                entity.HasIndex(preset => preset.UpdatedAtUtc).HasDatabaseName("IX_CompendiumPresets_UpdatedAtUtc");
                entity.HasIndex(preset => preset.IsActive).HasDatabaseName("IX_CompendiumPresets_IsActive");
                entity.HasOne(preset => preset.CreatedByUser).WithMany().HasForeignKey(preset => preset.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(preset => preset.LastModifiedByUser).WithMany().HasForeignKey(preset => preset.LastModifiedByUserId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<CompendiumPresetSection>(entity =>
            {
                entity.ToTable("CompendiumPresetSections");
                entity.Property(section => section.SectionKey).HasMaxLength(40).IsRequired();
                entity.Property(section => section.Name).HasMaxLength(120).IsRequired();
                entity.Property(section => section.NormalizedName).HasMaxLength(120).IsRequired();
                entity.HasIndex(section => new { section.PresetId, section.SectionKey })
                    .HasDatabaseName("UX_CompendiumPresetSections_Preset_Key")
                    .IsUnique();
                entity.HasIndex(section => new { section.PresetId, section.NormalizedName })
                    .HasDatabaseName("UX_CompendiumPresetSections_Preset_Name")
                    .IsUnique();
                entity.HasIndex(section => new { section.PresetId, section.SortOrder })
                    .HasDatabaseName("UX_CompendiumPresetSections_Preset_SortOrder")
                    .IsUnique();
                entity.HasOne(section => section.Preset)
                    .WithMany(preset => preset.Sections)
                    .HasForeignKey(section => section.PresetId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<CompendiumPresetProject>(entity =>
            {
                entity.ToTable("CompendiumPresetProjects");
                entity.Property(item => item.ProjectNameSnapshot).HasMaxLength(160).IsRequired();
                entity.Property(item => item.PrimaryFocalX).HasDefaultValue(.5d).IsRequired();
                entity.Property(item => item.PrimaryFocalY).HasDefaultValue(.5d).IsRequired();
                entity.Property(item => item.ImageSelectionMode).HasMaxLength(32).HasDefaultValue("Automatic").IsRequired();
                entity.Property(item => item.ImageFitMode).HasMaxLength(16).HasDefaultValue("Fill").IsRequired();
                entity.Property(item => item.ImageFitModeOverride).HasMaxLength(16);
                entity.Property(item => item.DossierLayout).HasMaxLength(32).HasDefaultValue("Automatic").IsRequired();
                entity.Property(item => item.DossierLayoutOverride).HasMaxLength(32);
                entity.Property(item => item.BalancedTextFlowMode).HasMaxLength(32).HasDefaultValue("SideColumn").IsRequired();
                entity.Property(item => item.BalancedTextFlowModeOverride).HasMaxLength(32);
                entity.Property(item => item.NarrativeAlignmentOverride).HasMaxLength(24);
                entity.Property(item => item.AdditionalNote).HasColumnType("text");
                entity.Property(item => item.DossierImageCount).HasDefaultValue(1).IsRequired();
                entity.Property(item => item.SupportingPhoto1FocalX).HasDefaultValue(.5d).IsRequired();
                entity.Property(item => item.SupportingPhoto1FocalY).HasDefaultValue(.5d).IsRequired();
                entity.Property(item => item.SupportingPhoto1FitMode).HasMaxLength(16).HasDefaultValue("Fill").IsRequired();
                entity.Property(item => item.SupportingPhoto2FocalX).HasDefaultValue(.5d).IsRequired();
                entity.Property(item => item.SupportingPhoto2FocalY).HasDefaultValue(.5d).IsRequired();
                entity.Property(item => item.SupportingPhoto2FitMode).HasMaxLength(16).HasDefaultValue("Fill").IsRequired();
                entity.Property(item => item.NarrativeSourceOverride).HasMaxLength(32);
                entity.Property(item => item.CustomSectionName).HasMaxLength(120);
                entity.HasIndex(item => new { item.PresetId, item.SortOrder }).HasDatabaseName("UX_CompendiumPresetProjects_Preset_SortOrder").IsUnique();
                entity.HasIndex(item => new { item.PresetId, item.ProjectId }).HasDatabaseName("UX_CompendiumPresetProjects_Preset_Project").IsUnique();
                entity.HasIndex(item => item.ProjectId).HasDatabaseName("IX_CompendiumPresetProjects_ProjectId");
                entity.HasIndex(item => item.CustomSectionId).HasDatabaseName("IX_CompendiumPresetProjects_CustomSectionId");
                entity.HasOne(item => item.Preset).WithMany(preset => preset.Projects).HasForeignKey(item => item.PresetId).OnDelete(DeleteBehavior.Cascade);
                entity.HasOne(item => item.Project).WithMany().HasForeignKey(item => item.ProjectId).OnDelete(DeleteBehavior.SetNull);
                entity.HasOne(item => item.CustomSection)
                    .WithMany(section => section.Projects)
                    .HasForeignKey(item => item.CustomSectionId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            builder.Entity<CompendiumPresetCoverImage>(entity =>
            {
                entity.ToTable("CompendiumPresetCoverImages");
                entity.Property(item => item.Surface).HasMaxLength(16).IsRequired();
                entity.Property(item => item.SlotKey).HasMaxLength(32).IsRequired();
                entity.Property(item => item.ImageMode).HasMaxLength(16).HasDefaultValue("Automatic").IsRequired();
                entity.Property(item => item.FitMode).HasMaxLength(16).HasDefaultValue("Fill").IsRequired();
                entity.Property(item => item.FocalX).HasDefaultValue(.5d).IsRequired();
                entity.Property(item => item.FocalY).HasDefaultValue(.5d).IsRequired();
                entity.HasIndex(item => new { item.PresetId, item.Surface, item.SlotKey })
                    .HasDatabaseName("UX_CompendiumPresetCoverImages_Preset_Surface_Slot")
                    .IsUnique();
                entity.HasIndex(item => item.PhotoId).HasDatabaseName("IX_CompendiumPresetCoverImages_PhotoId");
                entity.HasOne(item => item.Preset)
                    .WithMany(preset => preset.CoverImages)
                    .HasForeignKey(item => item.PresetId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<CompendiumPresetPhotoPreference>(entity =>
            {
                entity.ToTable("CompendiumPresetPhotoPreferences");
                entity.HasIndex(item => new { item.PresetId, item.ProjectId, item.PhotoId })
                    .HasDatabaseName("UX_CompendiumPresetPhotoPreferences_Preset_Project_Photo")
                    .IsUnique();
                entity.HasIndex(item => item.PhotoId).HasDatabaseName("IX_CompendiumPresetPhotoPreferences_PhotoId");
                entity.HasOne(item => item.Preset)
                    .WithMany(preset => preset.PhotoPreferences)
                    .HasForeignKey(item => item.PresetId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            // SECTION: Project briefing decks
            builder.Entity<ProjectBriefingDeck>(entity =>
            {
                entity.ToTable("ProjectBriefingDecks");
                entity.Property(deck => deck.OwnerUserId).HasMaxLength(450).IsRequired();
                entity.Property(deck => deck.LastModifiedByUserId).HasMaxLength(450);
                entity.Property(deck => deck.Name).HasMaxLength(160).IsRequired();
                entity.Property(deck => deck.NormalizedName).HasMaxLength(160).IsRequired();
                entity.Property(deck => deck.Description).HasMaxLength(600);
                entity.Property(deck => deck.Layout).HasConversion<string>().HasMaxLength(32).IsRequired();
                entity.Property(deck => deck.PresentationMode).HasConversion<string>().HasMaxLength(32).IsRequired();
                entity.Property(deck => deck.CostMode).HasConversion<string>().HasMaxLength(32).IsRequired();
                entity.Property(deck => deck.NarrativeMode).HasConversion<string>().HasMaxLength(32).IsRequired();
                entity.Property(deck => deck.PresentationTheme).HasConversion<string>().HasMaxLength(32).IsRequired();
                entity.Property(deck => deck.BrandingScope).HasConversion<string>().HasMaxLength(32).IsRequired();
                entity.Property(deck => deck.HandlingMarking).HasMaxLength(80);
                entity.Property(deck => deck.SelectionRulesJson).HasColumnType("jsonb");
                ConfigureRowVersion(entity);
                entity.Property(deck => deck.DeletedByUserId).HasMaxLength(450);
                entity.Property(deck => deck.Scope)
                    .HasConversion<string>()
                    .HasMaxLength(16)
                    .HasDefaultValue(ProjectBriefingDeckScope.Command)
                    .IsRequired();
                // Names are unique among live decks only: a deleted deck kept for restore does not
                // block reusing its name (a restore renames itself if the name was taken meanwhile).
                // Command decks share one set of names; each Project Officer's personal decks have
                // their own, so a personal deck never collides with a deck its owner cannot see.
                entity.HasIndex(deck => deck.NormalizedName)
                    .HasDatabaseName("UX_ProjectBriefingDecks_NormalizedName")
                    .IsUnique()
                    .HasFilter("\"DeletedAtUtc\" IS NULL AND \"Scope\" = 'Command'");
                entity.HasIndex(deck => new { deck.OwnerUserId, deck.NormalizedName })
                    .HasDatabaseName("UX_ProjectBriefingDecks_Personal_OwnerUserId_NormalizedName")
                    .IsUnique()
                    .HasFilter("\"DeletedAtUtc\" IS NULL AND \"Scope\" = 'Personal'");
                entity.HasIndex(deck => deck.DeletedAtUtc)
                    .HasDatabaseName("IX_ProjectBriefingDecks_DeletedAtUtc");
                entity.HasIndex(deck => deck.UpdatedAtUtc)
                    .HasDatabaseName("IX_ProjectBriefingDecks_UpdatedAtUtc");
                entity.HasIndex(deck => deck.OwnerUserId)
                    .HasDatabaseName("IX_ProjectBriefingDecks_OwnerUserId");
                entity.HasOne(deck => deck.OwnerUser)
                    .WithMany()
                    .HasForeignKey(deck => deck.OwnerUserId)
                    .OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(deck => deck.LastModifiedByUser)
                    .WithMany()
                    .HasForeignKey(deck => deck.LastModifiedByUserId)
                    .OnDelete(DeleteBehavior.SetNull);
                entity.HasOne(deck => deck.DeletedByUser)
                    .WithMany()
                    .HasForeignKey(deck => deck.DeletedByUserId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            builder.Entity<ProjectBriefingDeckItem>(entity =>
            {
                entity.ToTable("ProjectBriefingDeckItems");
                entity.Property(item => item.BriefDescriptionOverride).HasMaxLength(1200);
                entity.Property(item => item.SpeakerNotes).HasMaxLength(4000);
                // Rows written by earlier builds (and existing rows) take the database default.
                entity.Property(item => item.Presentation)
                    .HasConversion<string>()
                    .HasMaxLength(32)
                    .HasDefaultValue(ProjectBriefingItemPresentation.Slides)
                    .IsRequired();
                // Deleting the photo clears the choice; the deck then uses the cover photo again.
                entity.HasOne<ProjectPhoto>()
                    .WithMany()
                    .HasForeignKey(item => item.PhotoId)
                    .OnDelete(DeleteBehavior.SetNull);
                entity.HasIndex(item => new { item.DeckId, item.ProjectId }).IsUnique();
                entity.HasIndex(item => new { item.DeckId, item.SortOrder });
                entity.HasOne(item => item.Deck)
                    .WithMany(deck => deck.Items)
                    .HasForeignKey(item => item.DeckId)
                    .OnDelete(DeleteBehavior.Cascade);
                entity.HasOne(item => item.Project)
                    .WithMany()
                    .HasForeignKey(item => item.ProjectId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<ProjectCapabilityStatement>(entity =>
            {
                entity.ToTable("ProjectCapabilityStatements", table =>
                    table.HasCheckConstraint(
                        "CK_ProjectCapabilityStatements_DisplayOrder_Positive",
                        "\"DisplayOrder\" >= 1"));
                entity.Property(statement => statement.Statement)
                    .HasMaxLength(ProjectFieldLimits.CapabilityStatementMaxLength)
                    .IsRequired();
                entity.HasIndex(statement => new { statement.ProjectId, statement.DisplayOrder })
                    .IsUnique();
                entity.HasOne(statement => statement.Project)
                    .WithMany(project => project.CapabilityStatements)
                    .HasForeignKey(statement => statement.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ProjectKeyPoint>(entity =>
            {
                entity.ToTable("ProjectKeyPoints", table =>
                    table.HasCheckConstraint(
                        "CK_ProjectKeyPoints_Kind_Positive",
                        "\"Kind\" >= 1"));
                entity.HasKey(point => new { point.ProjectId, point.Kind });
                entity.Property(point => point.Kind)
                    .HasConversion<short>();
                entity.Property(point => point.Text)
                    .HasMaxLength(ProjectFieldLimits.KeyPointMaxLength)
                    .IsRequired();
                entity.HasOne(point => point.Project)
                    .WithMany(project => project.KeyPoints)
                    .HasForeignKey(point => point.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ProjectTechnicalSpecificationItem>(entity =>
            {
                entity.ToTable("ProjectTechnicalSpecificationItems", table =>
                    table.HasCheckConstraint(
                        "CK_ProjectTechnicalSpecificationItems_DisplayOrder_Positive",
                        "\"DisplayOrder\" >= 1"));
                entity.Property(item => item.Text)
                    .HasMaxLength(ProjectFieldLimits.TechnicalSpecificationItemMaxLength)
                    .IsRequired();
                entity.HasIndex(item => new { item.ProjectId, item.DisplayOrder })
                    .HasDatabaseName("UX_ProjectTechnicalSpecificationItems_Project_Order")
                    .IsUnique();
                entity.HasOne(item => item.Project)
                    .WithMany(project => project.TechnicalSpecificationItems)
                    .HasForeignKey(item => item.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<Project>(e =>
            {
                e.Property(x => x.Name).HasMaxLength(100).IsRequired();
                e.HasIndex(x => x.Name);
                e.Property(x => x.ProjectBrief).HasMaxLength(ProjectFieldLimits.ProjectBriefMaxLength);
                e.Property(x => x.Description).HasMaxLength(ProjectFieldLimits.DescriptionMaxLength);
                e.Property(x => x.ContentUpdatedByUserId).HasMaxLength(450);
                e.Property(x => x.CaseFileNumber).HasMaxLength(64);
                e.HasIndex(x => x.CaseFileNumber)
                    .HasDatabaseName("UX_Projects_CaseFileNumber")
                    .IsUnique()
                    .HasFilter("\"CaseFileNumber\" IS NOT NULL");
                ConfigureRowVersion(e);
                e.Property(x => x.CreatedByUserId).HasMaxLength(64).IsRequired();
                e.Property(x => x.ArmService).HasMaxLength(200);
                e.Property(x => x.YearOfDevelopment);
                e.Property(x => x.CostLakhs).HasColumnType("numeric(18,2)");
                e.Property(x => x.CoverPhotoVersion).HasDefaultValue(1).IsConcurrencyToken();
                e.Property(x => x.FeaturedVideoVersion).HasDefaultValue(1).IsConcurrencyToken();
                e.Property(x => x.LifecycleStatus)
                    .HasConversion<string>()
                    .HasMaxLength(32)
                    .HasDefaultValue(ProjectLifecycleStatus.Active)
                    .HasSentinel(ProjectLifecycleStatus.Active)
                    .IsRequired();
                e.Property(x => x.IsLegacy).HasDefaultValue(false);
                e.Property(x => x.CompletedOn).HasColumnType("date");
                e.Property(x => x.CompletedYear);
                e.Property(x => x.CompletedMonth).HasColumnType("smallint");
                e.Property(x => x.CancelledOn).HasColumnType("date");
                e.Property(x => x.CancelReason).HasMaxLength(512);
                e.HasIndex(x => x.LifecycleStatus);
                e.HasIndex(x => x.IsLegacy);
                e.HasIndex(x => x.CompletedYear);
                e.ToTable(table =>
                {
                    table.HasCheckConstraint(
                        "CK_Projects_CompletedMonth_Range",
                        "\"CompletedMonth\" IS NULL OR (\"CompletedMonth\" BETWEEN 1 AND 12)");
                    table.HasCheckConstraint(
                        "CK_Projects_CompletedMonth_RequiresYear",
                        "\"CompletedMonth\" IS NULL OR \"CompletedYear\" IS NOT NULL");
                    table.HasCheckConstraint(
                        "CK_Projects_ExactCompletion_ClearsMonth",
                        "\"CompletedOn\" IS NULL OR \"CompletedMonth\" IS NULL");
                });
                e.HasMany(x => x.Photos)
                    .WithOne(x => x.Project)
                    .HasForeignKey(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
                e.HasOne<ProjectPhoto>()
                    .WithMany()
                    .HasForeignKey(x => x.CoverPhotoId)
                    .OnDelete(DeleteBehavior.SetNull);
                e.HasMany(x => x.Videos)
                    .WithOne(x => x.Project)
                    .HasForeignKey(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
                e.HasOne<ProjectVideo>()
                    .WithMany()
                    .HasForeignKey(x => x.FeaturedVideoId)
                    .OnDelete(DeleteBehavior.SetNull);
                e.HasOne(x => x.Category)
                    .WithMany(x => x.Projects)
                    .HasForeignKey(x => x.CategoryId)
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.TechnicalCategory)
                    .WithMany(x => x.Projects)
                    .HasForeignKey(x => x.TechnicalCategoryId)
                    .OnDelete(DeleteBehavior.Restrict);
                // SECTION: Project type relationship
                e.HasOne(x => x.ProjectType)
                    .WithMany(x => x.Projects)
                    .HasForeignKey(x => x.ProjectTypeId)
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasIndex(x => x.ProjectTypeId);
                e.HasOne(x => x.SponsoringUnit)
                    .WithMany(x => x.Projects)
                    .HasForeignKey(x => x.SponsoringUnitId)
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.SponsoringLineDirectorate)
                    .WithMany(x => x.Projects)
                    .HasForeignKey(x => x.SponsoringLineDirectorateId)
                    .OnDelete(DeleteBehavior.Restrict);
                e.Property(x => x.PncApplicable).HasDefaultValue(true);
                e.Property(x => x.PublishedPlanningInputVersion).HasDefaultValue(PlanningInputVersions.Legacy);
                e.Property(x => x.PlanApprovedByUserId).HasMaxLength(450);
                e.HasOne(x => x.PlanApprovedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.PlanApprovedByUserId)
                    .OnDelete(DeleteBehavior.SetNull);

                e.Property(x => x.IsArchived).HasDefaultValue(false);
                e.Property(x => x.ArchivedAt);
                e.Property(x => x.ArchivedByUserId).HasMaxLength(450);
                // SECTION: Build flag
                e.Property(x => x.IsBuild).HasDefaultValue(false);
                e.Property(x => x.IsDeleted).HasDefaultValue(false);
                e.Property(x => x.DeletedAt);
                e.Property(x => x.DeletedByUserId).HasMaxLength(450);
                e.Property(x => x.DeleteReason).HasMaxLength(512);
                e.Property(x => x.DeleteMethod).HasMaxLength(32);
                e.Property(x => x.DeleteApprovedByUserId).HasMaxLength(450);

                e.HasIndex(x => new { x.IsDeleted, x.IsArchived })
                    .HasDatabaseName("IX_Projects_IsDeleted_IsArchived");

                if (Database.IsSqlServer())
                {
                    e.HasIndex(x => x.IsDeleted)
                        .HasDatabaseName("IX_Projects_IsDeleted_Filtered")
                        .HasFilter("[IsDeleted] = 1");
                }
                else if (Database.IsNpgsql())
                {
                    e.HasIndex(x => x.IsDeleted)
                        .HasDatabaseName("IX_Projects_IsDeleted_Filtered")
                        .HasFilter("\"IsDeleted\" = TRUE");
                }
                else
                {
                    e.HasIndex(x => x.IsDeleted)
                        .HasDatabaseName("IX_Projects_IsDeleted");
                }
            });

            builder.Entity<PdfIngestionRun>(e =>
            {
                // Hand-written migration 20261226080013_AddPdfIngestionRuns.
                e.ToTable("PdfIngestionRuns");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).ValueGeneratedNever();
                e.Property(x => x.StartedAtUtc).HasColumnType("timestamp with time zone");
                e.Property(x => x.CompletedAtUtc).HasColumnType("timestamp with time zone");
                e.Property(x => x.InitiatedBy).HasMaxLength(256);
                e.Property(x => x.Status).HasMaxLength(64).IsRequired();
                e.Property(x => x.SourcesJson).HasColumnType("text").IsRequired();
                e.Property(x => x.FailuresJson).HasColumnType("text").IsRequired();
                e.Property(x => x.TraceId).HasMaxLength(128);
                e.HasIndex(x => x.CompletedAtUtc).HasDatabaseName("IX_PdfIngestionRuns_CompletedAtUtc");
            });

            builder.Entity<ProjectLegacyImport>(e =>
            {
                e.ToTable("ProjectLegacyImports");
                e.Property(x => x.ImportedAtUtc).HasColumnType("timestamp without time zone");
                e.Property(x => x.ImportedByUserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.SourceFileHashSha256).HasMaxLength(128);
                e.HasIndex(x => new { x.ProjectCategoryId, x.TechnicalCategoryId })
                    .IsUnique()
                    .HasDatabaseName("UX_ProjectLegacyImport_Category_Tech");
                e.HasOne(x => x.ProjectCategory)
                    .WithMany()
                    .HasForeignKey(x => x.ProjectCategoryId)
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.TechnicalCategory)
                    .WithMany()
                    .HasForeignKey(x => x.TechnicalCategoryId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<ProjectAudit>(e =>
            {
                e.Property(x => x.Action)
                    .IsRequired()
                    .HasMaxLength(32);
                e.Property(x => x.PerformedByUserId)
                    .IsRequired()
                    .HasMaxLength(450);
                e.Property(x => x.PerformedAt)
                    .HasDefaultValueSql("now() at time zone 'utc'");
                e.Property(x => x.Reason)
                    .HasMaxLength(512);
                e.Property(x => x.MetadataJson)
                    .HasMaxLength(4000);
                e.HasIndex(x => new { x.ProjectId, x.PerformedAt })
                    .HasDatabaseName("IX_ProjectAudit_ProjectId_PerformedAt");

                e.HasOne(x => x.Project)
                    .WithMany()
                    .HasForeignKey(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);

                e.HasOne(x => x.PerformedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.PerformedByUserId)
                    .OnDelete(DeleteBehavior.Restrict);

                if (Database.IsSqlServer())
                {
                    e.Property(x => x.PerformedAt)
                        .HasDefaultValueSql("GETUTCDATE()");
                }
                else if (!Database.IsNpgsql())
                {
                    e.Property(x => x.PerformedAt)
                        .HasDefaultValueSql("CURRENT_TIMESTAMP");
                }
            });

            builder.Entity<ProjectPhoto>(e =>
            {
                e.Property(x => x.StorageKey).HasMaxLength(260).IsRequired();
                e.Property(x => x.OriginalFileName).HasMaxLength(260).IsRequired();
                e.Property(x => x.ContentType).HasMaxLength(128).IsRequired();
                e.Property(x => x.Caption).HasMaxLength(512);
                // SECTION: Photo quality metadata defaults
                e.Property(x => x.IsLowResolution).HasDefaultValue(false);
                e.Property(x => x.TotId).IsRequired(false);
                e.Property(x => x.Version).HasDefaultValue(1).IsConcurrencyToken();
                e.Property(x => x.Ordinal).HasDefaultValue(1);
                e.Property(x => x.CreatedUtc).HasDefaultValueSql("now() at time zone 'utc'");
                e.Property(x => x.UpdatedUtc).HasDefaultValueSql("now() at time zone 'utc'");
                e.HasIndex(x => new { x.ProjectId, x.Ordinal }).IsUnique();
                e.HasIndex(x => new { x.ProjectId, x.TotId });

                if (Database.IsSqlServer())
                {
                    e.HasIndex(nameof(ProjectPhoto.ProjectId))
                        .HasDatabaseName("UX_ProjectPhotos_Cover")
                        .IsUnique()
                        .HasFilter("[IsCover] = 1");
                    e.Property(x => x.CreatedUtc).HasDefaultValueSql("GETUTCDATE()");
                    e.Property(x => x.UpdatedUtc).HasDefaultValueSql("GETUTCDATE()");
                }
                else if (Database.IsNpgsql())
                {
                    e.HasIndex(nameof(ProjectPhoto.ProjectId))
                        .HasDatabaseName("UX_ProjectPhotos_Cover")
                        .IsUnique()
                        .HasFilter("\"IsCover\" = TRUE");
                }
                else
                {
                    e.HasIndex(x => x.ProjectId).HasDatabaseName("IX_ProjectPhotos_ProjectId");
                    e.Property(x => x.CreatedUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                    e.Property(x => x.UpdatedUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                }

                e.HasOne(x => x.Tot)
                    .WithMany()
                    .HasForeignKey(x => x.TotId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            builder.Entity<VisitType>(e =>
            {
                ConfigureRowVersion(e);
                e.Property(x => x.Name).HasMaxLength(128).IsRequired();
                e.HasIndex(x => x.Name).IsUnique();
                e.Property(x => x.Description).HasMaxLength(512);
                e.Property(x => x.CreatedByUserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.LastModifiedByUserId).HasMaxLength(450);
                e.Property(x => x.IsActive).HasDefaultValue(true);
                e.Property(x => x.CreatedAtUtc).HasDefaultValueSql("now() at time zone 'utc'");

                if (Database.IsNpgsql())
                {
                    e.Property(x => x.CreatedAtUtc).HasColumnType("timestamp with time zone");
                    e.Property(x => x.LastModifiedAtUtc).HasColumnType("timestamp with time zone");
                }

                if (Database.IsSqlServer())
                {
                    e.Property(x => x.CreatedAtUtc).HasDefaultValueSql("GETUTCDATE()");
                }
                else if (!Database.IsNpgsql())
                {
                    e.Property(x => x.CreatedAtUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                }
            });

            builder.Entity<Visit>(e =>
            {
                ConfigureRowVersion(e);
                e.Property(x => x.DateOfVisit).HasColumnType("date").IsRequired();
                e.Property(x => x.VisitorName).HasMaxLength(200).IsRequired();
                e.Property(x => x.Strength).IsRequired();
                e.Property(x => x.Remarks).HasMaxLength(2000);
                e.Property(x => x.CreatedByUserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.LastModifiedByUserId).HasMaxLength(450);
                e.Property(x => x.CreatedAtUtc).HasDefaultValueSql("now() at time zone 'utc'");
                e.Property(x => x.LastModifiedAtUtc);

                if (Database.IsNpgsql())
                {
                    e.Property(x => x.CreatedAtUtc).HasColumnType("timestamp with time zone");
                    e.Property(x => x.LastModifiedAtUtc).HasColumnType("timestamp with time zone");
                }

                e.HasIndex(x => x.DateOfVisit).HasDatabaseName("IX_Visits_DateOfVisit");
                e.HasIndex(x => x.VisitTypeId).HasDatabaseName("IX_Visits_VisitTypeId");

                e.HasOne(x => x.VisitType)
                    .WithMany(x => x.Visits)
                    .HasForeignKey(x => x.VisitTypeId)
                    .OnDelete(DeleteBehavior.Restrict);

                e.HasOne(x => x.CoverPhoto)
                    .WithMany()
                    .HasForeignKey(x => x.CoverPhotoId)
                    .OnDelete(DeleteBehavior.ClientSetNull); // avoid circular cascade when deleting a visit with a cover photo

                if (Database.IsSqlServer())
                {
                    e.Property(x => x.CreatedAtUtc).HasDefaultValueSql("GETUTCDATE()");
                }
                else if (!Database.IsNpgsql())
                {
                    e.Property(x => x.CreatedAtUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                }
            });

            builder.Entity<VisitPhoto>(e =>
            {
                e.Property(x => x.StorageKey).HasMaxLength(260).IsRequired();
                e.Property(x => x.ContentType).HasMaxLength(128).IsRequired();
                e.Property(x => x.Caption).HasMaxLength(512);
                e.Property(x => x.VersionStamp).HasMaxLength(64).IsRequired();
                e.Property(x => x.CreatedAtUtc).HasDefaultValueSql("now() at time zone 'utc'");

                if (Database.IsNpgsql())
                {
                    e.Property(x => x.CreatedAtUtc).HasColumnType("timestamp with time zone");
                }

                e.HasIndex(x => new { x.VisitId, x.CreatedAtUtc }).HasDatabaseName("IX_VisitPhotos_VisitId_CreatedAtUtc");

                e.HasOne(x => x.Visit)
                    .WithMany(x => x.Photos)
                    .HasForeignKey(x => x.VisitId)
                    .OnDelete(DeleteBehavior.Cascade);

                if (Database.IsSqlServer())
                {
                    e.Property(x => x.CreatedAtUtc).HasDefaultValueSql("GETUTCDATE()");
                }
                else if (!Database.IsNpgsql())
                {
                    e.Property(x => x.CreatedAtUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                }
            });

            builder.Entity<ProliferationYearly>(b =>
            {
                b.ToTable("ProliferationYearly");
                b.HasKey(x => x.Id);
                ConfigureRowVersion(b);
                b.Property(x => x.Source).HasConversion<int>();
                b.HasIndex(x => new { x.ProjectId, x.Source, x.Year })
                    .HasDatabaseName("IX_ProlifYearly_Project_Source_Year");
                // One approved annual figure per project, source and year (ApprovalStatus 1 =
                // Approved). The migration creates it only when live data already complies.
                b.HasIndex(x => new { x.ProjectId, x.Source, x.Year }, "UX_ProlifYearly_ApprovedYear")
                    .IsUnique()
                    .HasFilter("\"ApprovalStatus\" = 1");
                b.HasIndex(x => x.AmendsId)
                    .HasDatabaseName("IX_ProlifYearly_AmendsId");
                // At most one pending amendment per approved record, enforced by the database
                // so two concurrent amendments cannot both be filed.
                b.HasIndex(x => x.AmendsId, "UX_ProlifYearly_PendingAmendment")
                    .IsUnique()
                    .HasFilter("\"AmendsId\" IS NOT NULL AND \"ApprovalStatus\" = 0");
                // An amendment cannot outlive, or be filed against, a deleted record.
                b.HasOne<ProliferationYearly>()
                    .WithMany()
                    .HasForeignKey(x => x.AmendsId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ProliferationGranular>(b =>
            {
                b.ToTable("ProliferationGranular");
                b.HasKey(x => x.Id);
                ConfigureRowVersion(b);
                b.Property(x => x.Source).HasConversion<int>();
                b.Property(x => x.UnitName).HasMaxLength(200);
                // SECTION: Indexes
                b.HasIndex(x => new { x.ProjectId, x.Source, x.ProliferationDate });
                b.HasIndex(x => x.UnitName)
                    .HasDatabaseName("IX_ProlifGranular_UnitName");
                b.HasIndex(x => new { x.UnitName, x.ProliferationDate })
                    .HasDatabaseName("IX_ProlifGranular_UnitName_ProliferationDate");
                b.HasIndex(x => x.AmendsId)
                    .HasDatabaseName("IX_ProlifGranular_AmendsId");
                b.HasIndex(x => x.AmendsId, "UX_ProlifGranular_PendingAmendment")
                    .IsUnique()
                    .HasFilter("\"AmendsId\" IS NOT NULL AND \"ApprovalStatus\" = 0");
                b.HasOne<ProliferationGranular>()
                    .WithMany()
                    .HasForeignKey(x => x.AmendsId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ProliferationYearPreference>(b =>
            {
                b.ToTable("ProliferationYearPreference");
                b.HasKey(x => x.Id);
                b.Property(x => x.Source).HasConversion<int>();
                b.Property(x => x.Mode).HasConversion<int>();
                b.HasIndex(x => new { x.ProjectId, x.Source, x.Year })
                    .IsUnique()
                    .HasDatabaseName("UX_ProlifYearPref_Project_Source_Year");
            });

            builder.Entity<IprRecord>(entity =>
            {
                ConfigureRowVersion(entity);
                entity.ToTable("IprRecords");
                entity.Property(x => x.IprFilingNumber).HasMaxLength(128).IsRequired();
                entity.Property(x => x.Title).HasMaxLength(256);
                entity.Property(x => x.Notes).HasMaxLength(2000);
                entity.Property(x => x.FiledBy).HasMaxLength(128);
                entity.Property(x => x.Type)
                    .HasConversion<string>()
                    .HasMaxLength(32)
                    .IsRequired();
                entity.Property(x => x.Status)
                    .HasConversion<string>()
                    .HasMaxLength(32)
                    .IsRequired();
                entity.HasIndex(x => x.ProjectId);
                entity.HasIndex(x => x.Type);
                entity.HasIndex(x => x.Status);
                entity.HasIndex(x => x.IprFilingNumber);
                entity.HasIndex(x => new { x.IprFilingNumber, x.Type })
                    .HasDatabaseName("UX_IprRecords_FilingNumber_Type")
                    .IsUnique();
                entity.HasOne(x => x.Project)
                    .WithMany()
                    .HasForeignKey(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.SetNull);
                entity.HasMany(x => x.Attachments)
                    .WithOne(x => x.Record)
                    .HasForeignKey(x => x.IprRecordId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<IprAttachment>(entity =>
            {
                ConfigureRowVersion(entity);
                entity.ToTable("IprAttachments");
                entity.Property(x => x.StorageKey).HasMaxLength(260).IsRequired();
                entity.Property(x => x.OriginalFileName).HasMaxLength(260).IsRequired();
                entity.Property(x => x.ContentType).HasMaxLength(128).IsRequired();
                entity.Property(x => x.UploadedByUserId).HasMaxLength(450).IsRequired();
                entity.HasIndex(x => x.IprRecordId);
                entity.HasOne(x => x.UploadedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.UploadedByUserId)
                    .OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(x => x.ArchivedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.ArchivedByUserId)
                    .OnDelete(DeleteBehavior.SetNull);
            });


            builder.Entity<FfcCountry>(entity =>
            {
                ConfigureRowVersion(entity);
                entity.ToTable("FfcCountries");
                entity.Property(x => x.Name).HasMaxLength(100).IsRequired();
                entity.Property(x => x.IsoCode).HasMaxLength(3).IsRequired();
                entity.Property(x => x.IsActive).HasDefaultValue(true);
                entity.Property(x => x.CreatedAt).HasDefaultValueSql("now() at time zone 'utc'");
                entity.Property(x => x.UpdatedAt).HasDefaultValueSql("now() at time zone 'utc'");

                if (Database.IsNpgsql())
                {
                    entity.Property(x => x.CreatedAt).HasColumnType("timestamp with time zone");
                    entity.Property(x => x.UpdatedAt).HasColumnType("timestamp with time zone");
                }

                entity.HasIndex(x => x.Name)
                    .IsUnique()
                    .HasDatabaseName("UX_FfcCountries_Name");

                entity.HasIndex(x => x.IsoCode)
                    .IsUnique()
                    .HasDatabaseName("UX_FfcCountries_IsoCode");
            });

            builder.Entity<FfcRecord>(entity =>
            {
                ConfigureRowVersion(entity);
                entity.ToTable("FfcRecords");
                entity.Property(x => x.Year).HasColumnType("smallint");
                entity.Property(x => x.IpaYes).HasDefaultValue(false);
                entity.Property(x => x.GslYes).HasDefaultValue(false);
                entity.Property(x => x.DeliveryYes).HasDefaultValue(false);
                entity.Property(x => x.InstallationYes).HasDefaultValue(false);
                entity.Property(x => x.IsDeleted).HasDefaultValue(false);
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450);
                entity.Property(x => x.CreatedAt).HasDefaultValueSql("now() at time zone 'utc'");
                entity.Property(x => x.UpdatedAt).HasDefaultValueSql("now() at time zone 'utc'");

                if (Database.IsNpgsql())
                {
                    entity.Property(x => x.CreatedAt).HasColumnType("timestamp with time zone");
                    entity.Property(x => x.UpdatedAt).HasColumnType("timestamp with time zone");
                }

                var activeCountryYearIndex = entity.HasIndex(x => new { x.CountryId, x.Year })
                    .IsUnique()
                    .HasDatabaseName("UX_FfcRecords_CountryId_Year_Active");

                activeCountryYearIndex.HasFilter(Database.IsNpgsql()
                    ? "\"IsDeleted\" = FALSE"
                    : "\"IsDeleted\" = 0");
                entity.HasIndex(x => new { x.IpaYes, x.GslYes, x.DeliveryYes, x.InstallationYes })
                    .HasDatabaseName("IX_FfcRecords_StatusFlags");

                entity.HasOne(x => x.Country)
                    .WithMany(x => x.Records)
                    .HasForeignKey(x => x.CountryId)
                    .OnDelete(DeleteBehavior.Restrict);

                entity.HasMany(x => x.Projects)
                    .WithOne(x => x.Record)
                    .HasForeignKey(x => x.FfcRecordId)
                    .OnDelete(DeleteBehavior.Cascade);

                entity.HasMany(x => x.Attachments)
                    .WithOne(x => x.Record)
                    .HasForeignKey(x => x.FfcRecordId)
                    .OnDelete(DeleteBehavior.Cascade);

                entity.ToTable(tb =>
                {
                    tb.HasCheckConstraint("CK_FfcRecords_IpaDateRequiresFlag", "\"IpaDate\" IS NULL OR \"IpaYes\" = TRUE");
                    tb.HasCheckConstraint("CK_FfcRecords_GslDateRequiresFlag", "\"GslDate\" IS NULL OR \"GslYes\" = TRUE");
                    tb.HasCheckConstraint("CK_FfcRecords_DeliveryDateRequiresFlag", "\"DeliveryDate\" IS NULL OR \"DeliveryYes\" = TRUE");
                    tb.HasCheckConstraint("CK_FfcRecords_InstallationDateRequiresFlag", "\"InstallationDate\" IS NULL OR \"InstallationYes\" = TRUE");
                });
            });

            builder.Entity<FfcProject>(entity =>
            {
                ConfigureRowVersion(entity);
                entity.ToTable("FfcProjects");
                entity.Property(x => x.Name).HasMaxLength(256).IsRequired();
                entity.Property(x => x.Remarks).HasColumnType("text");
                entity.Property(x => x.Quantity).HasDefaultValue(1);
                entity.Property(x => x.IsDelivered).HasDefaultValue(false);
                entity.Property(x => x.IsInstalled).HasDefaultValue(false);
                entity.Property(x => x.CreatedAt).HasDefaultValueSql("now() at time zone 'utc'");
                entity.Property(x => x.UpdatedAt).HasDefaultValueSql("now() at time zone 'utc'");

                if (Database.IsNpgsql())
                {
                    entity.Property(x => x.CreatedAt).HasColumnType("timestamp with time zone");
                    entity.Property(x => x.UpdatedAt).HasColumnType("timestamp with time zone");
                }

                entity.HasIndex(x => x.FfcRecordId)
                    .HasDatabaseName("IX_FfcProjects_FfcRecordId");
                entity.HasIndex(x => x.LinkedProjectId)
                    .HasDatabaseName("IX_FfcProjects_LinkedProjectId");

                entity.HasIndex(x => new { x.FfcRecordId, x.LinkedProjectId })
                    .IsUnique()
                    .HasFilter("\"LinkedProjectId\" IS NOT NULL")
                    .HasDatabaseName("UX_FfcProjects_Record_LinkedProject");

                entity.HasOne(x => x.Record)
                    .WithMany(x => x.Projects)
                    .HasForeignKey(x => x.FfcRecordId)
                    .OnDelete(DeleteBehavior.Cascade);

                entity.HasOne(x => x.LinkedProject)
                    .WithMany()
                    .HasForeignKey(x => x.LinkedProjectId)
                    .OnDelete(DeleteBehavior.SetNull);

                entity.ToTable(tb =>
                {
                    tb.HasCheckConstraint("CK_FfcProjects_Quantity_Positive", "\"Quantity\" > 0");
                    tb.HasCheckConstraint(
                        "CK_FfcProjects_DeliveredOn_RequiresFlag",
                        "\"DeliveredOn\" IS NULL OR \"IsDelivered\" = TRUE");
                    tb.HasCheckConstraint(
                        "CK_FfcProjects_InstalledOn_RequiresFlag",
                        "\"InstalledOn\" IS NULL OR \"IsInstalled\" = TRUE");
                    tb.HasCheckConstraint(
                        "CK_FfcProjects_Installed_RequiresDelivered",
                        "\"IsInstalled\" = FALSE OR \"IsDelivered\" = TRUE");
                    tb.HasCheckConstraint(
                        "CK_FfcProjects_InstallationDate_NotBeforeDeliveryDate",
                        "\"DeliveredOn\" IS NULL OR \"InstalledOn\" IS NULL OR \"InstalledOn\" >= \"DeliveredOn\"");
                });
            });

            builder.Entity<FfcAttachment>(entity =>
            {
                entity.ToTable("FfcAttachments");

                var kindConverter = new ValueConverter<FfcAttachmentKind, string>(
                    static value => value.ToString().ToUpperInvariant(),
                    static value => Enum.Parse<FfcAttachmentKind>(value, true));

                var kindComparer = new ValueComparer<FfcAttachmentKind>(
                    static (left, right) => left == right,
                    static value => value.GetHashCode(),
                    static value => value);

                entity.Property(x => x.Kind)
                    .HasConversion(kindConverter, kindComparer)
                    .HasMaxLength(16)
                    .IsRequired();

                entity.Property(x => x.FilePath).HasMaxLength(1024).IsRequired();
                entity.Property(x => x.ContentType).HasMaxLength(128).IsRequired();
                entity.Property(x => x.SizeBytes).HasColumnType("bigint");
                entity.Property(x => x.ChecksumSha256).HasMaxLength(64);
                entity.Property(x => x.Caption).HasMaxLength(256);
                entity.Property(x => x.UploadedByUserId).HasMaxLength(450);
                entity.Property(x => x.UploadedAt).HasDefaultValueSql("now() at time zone 'utc'");

                if (Database.IsNpgsql())
                {
                    entity.Property(x => x.UploadedAt).HasColumnType("timestamp with time zone");
                }

                entity.HasIndex(x => x.FfcRecordId)
                    .HasDatabaseName("IX_FfcAttachments_FfcRecordId");
                entity.HasIndex(x => x.Kind)
                    .HasDatabaseName("IX_FfcAttachments_Kind");

                entity.HasOne(x => x.Record)
                    .WithMany(x => x.Attachments)
                    .HasForeignKey(x => x.FfcRecordId)
                    .OnDelete(DeleteBehavior.Cascade);

                entity.ToTable(tb =>
                {
                    tb.HasCheckConstraint("CK_FfcAttachments_SizeBytes", "\"SizeBytes\" >= 0");
                });
            });


            builder.Entity<SocialMediaEventType>(e =>
            {
                ConfigureRowVersion(e);
                e.ToTable("SocialMediaEventTypes");
                e.Property(x => x.Name).HasMaxLength(128).IsRequired();
                e.HasIndex(x => x.Name).IsUnique();
                e.Property(x => x.Description).HasMaxLength(512);
                e.Property(x => x.CreatedByUserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.LastModifiedByUserId).HasMaxLength(450);
                e.Property(x => x.IsActive).HasDefaultValue(true);
                e.Property(x => x.CreatedAtUtc).HasDefaultValueSql("now() at time zone 'utc'");

                if (Database.IsNpgsql())
                {
                    e.Property(x => x.CreatedAtUtc).HasColumnType("timestamp with time zone");
                    e.Property(x => x.LastModifiedAtUtc).HasColumnType("timestamp with time zone");
                }

                if (Database.IsSqlServer())
                {
                    e.Property(x => x.CreatedAtUtc).HasDefaultValueSql("GETUTCDATE()");
                }
                else if (!Database.IsNpgsql())
                {
                    e.Property(x => x.CreatedAtUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                }

                var typeSeedCreatedAt = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
                e.HasData(
                    new SocialMediaEventType
                    {
                        Id = new Guid("9ddf8646-7070-4f7a-9fa0-8cb19f4a0d5b"),
                        Name = "Campaign Launch",
                        Description = "Coverage for new campaign announcements and kick-off posts.",
                        IsActive = true,
                        CreatedAtUtc = typeSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("6f9c44f5-99f2-47f6-9473-d0b6a324b825").ToByteArray()
                    },
                    new SocialMediaEventType
                    {
                        Id = new Guid("fa2f60fa-7d4f-4f60-a84b-e8f64dce0b73"),
                        Name = "Milestone Update",
                        Description = "Highlights of major delivery milestones shared online.",
                        IsActive = true,
                        CreatedAtUtc = typeSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("0bb8e628-9d48-47da-9305-2b6e6f8da5c6").ToByteArray()
                    },
                    new SocialMediaEventType
                    {
                        Id = new Guid("0b35f77a-4ef6-4a0a-85f9-9fa0b1b0c353"),
                        Name = "Community Engagement",
                        Description = "Stories focused on community outreach and engagement.",
                        IsActive = true,
                        CreatedAtUtc = typeSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("6b1a659c-f4cb-4c90-8a36-8ff6b9355e7d").ToByteArray()
                    });
            });

            builder.Entity<SocialMediaPlatform>(e =>
            {
                ConfigureRowVersion(e);
                e.ToTable("SocialMediaPlatforms");
                e.Property(x => x.Name).HasMaxLength(128).IsRequired();
                e.HasIndex(x => x.Name).IsUnique();
                e.Property(x => x.Description).HasMaxLength(512);
                e.Property(x => x.CreatedByUserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.LastModifiedByUserId).HasMaxLength(450);
                e.Property(x => x.IsActive).HasDefaultValue(true);
                e.Property(x => x.CreatedAtUtc).HasDefaultValueSql("now() at time zone 'utc'");

                if (Database.IsNpgsql())
                {
                    e.Property(x => x.CreatedAtUtc).HasColumnType("timestamp with time zone");
                    e.Property(x => x.LastModifiedAtUtc).HasColumnType("timestamp with time zone");
                }

                if (Database.IsSqlServer())
                {
                    e.Property(x => x.CreatedAtUtc).HasDefaultValueSql("GETUTCDATE()");
                }
                else if (!Database.IsNpgsql())
                {
                    e.Property(x => x.CreatedAtUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                }
            });

            builder.Entity<SocialMediaEvent>(e =>
            {
                ConfigureRowVersion(e);
                e.ToTable("SocialMediaEvents");
                e.Property(x => x.DateOfEvent).HasColumnType("date").IsRequired();
                e.Property(x => x.Title).HasMaxLength(200).IsRequired();
                e.Property(x => x.Description).HasMaxLength(2000);
                e.Property(x => x.CreatedByUserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.LastModifiedByUserId).HasMaxLength(450);
                e.Property(x => x.CreatedAtUtc).HasDefaultValueSql("now() at time zone 'utc'");

                if (Database.IsNpgsql())
                {
                    e.Property(x => x.CreatedAtUtc).HasColumnType("timestamp with time zone");
                    e.Property(x => x.LastModifiedAtUtc).HasColumnType("timestamp with time zone");
                }

                e.HasIndex(x => x.DateOfEvent).HasDatabaseName("IX_SocialMediaEvents_DateOfEvent");
                e.HasIndex(x => x.SocialMediaEventTypeId).HasDatabaseName("IX_SocialMediaEvents_SocialMediaEventTypeId");
                e.HasIndex(x => x.SocialMediaPlatformId).HasDatabaseName("IX_SocialMediaEvents_SocialMediaPlatformId");

                e.HasOne(x => x.SocialMediaEventType)
                    .WithMany(x => x.Events)
                    .HasForeignKey(x => x.SocialMediaEventTypeId)
                    .OnDelete(DeleteBehavior.Restrict);

                e.HasOne(x => x.SocialMediaPlatform)
                    .WithMany()
                    .HasForeignKey(x => x.SocialMediaPlatformId)
                    .OnDelete(DeleteBehavior.Restrict);

                e.HasOne(x => x.CoverPhoto)
                    .WithMany()
                    .HasForeignKey(x => x.CoverPhotoId)
                    .OnDelete(DeleteBehavior.ClientSetNull);

                if (Database.IsSqlServer())
                {
                    e.Property(x => x.CreatedAtUtc).HasDefaultValueSql("GETUTCDATE()");
                }
                else if (!Database.IsNpgsql())
                {
                    e.Property(x => x.CreatedAtUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                }
            });

            builder.Entity<SocialMediaEventPhoto>(e =>
            {
                ConfigureRowVersion(e);
                e.ToTable("SocialMediaEventPhotos");
                e.Property(x => x.StorageKey).HasMaxLength(260).IsRequired();
                e.Property(x => x.StoragePath).HasMaxLength(512).HasDefaultValue(string.Empty).IsRequired();
                e.Property(x => x.ContentType).HasMaxLength(128).IsRequired();
                e.Property(x => x.Caption).HasMaxLength(512);
                e.Property(x => x.VersionStamp).HasMaxLength(64).IsRequired();
                e.Property(x => x.CreatedByUserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.LastModifiedByUserId).HasMaxLength(450);
                e.Property(x => x.IsCover).HasDefaultValue(false);
                e.Property(x => x.CreatedAtUtc).HasDefaultValueSql("now() at time zone 'utc'");

                if (Database.IsNpgsql())
                {
                    e.Property(x => x.CreatedAtUtc).HasColumnType("timestamp with time zone");
                    e.Property(x => x.LastModifiedAtUtc).HasColumnType("timestamp with time zone");
                }

                e.HasIndex(x => new { x.SocialMediaEventId, x.CreatedAtUtc })
                    .HasDatabaseName("IX_SocialMediaEventPhotos_EventId_CreatedAtUtc");

                var coverIndex = e.HasIndex(x => new { x.SocialMediaEventId, x.IsCover })
                    .IsUnique()
                    .HasDatabaseName("UX_SocialMediaEventPhotos_IsCover");

                if (Database.IsSqlServer())
                {
                    e.Property(x => x.CreatedAtUtc).HasDefaultValueSql("GETUTCDATE()");
                    coverIndex.HasFilter("[IsCover] = 1");
                }
                else if (Database.IsNpgsql())
                {
                    coverIndex.HasFilter("\"IsCover\" = TRUE");
                }
                else
                {
                    e.Property(x => x.CreatedAtUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                }

                e.HasOne(x => x.SocialMediaEvent)
                    .WithMany(x => x.Photos)
                    .HasForeignKey(x => x.SocialMediaEventId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ProjectVideo>(e =>
            {
                e.Property(x => x.StorageKey).HasMaxLength(260).IsRequired();
                e.Property(x => x.OriginalFileName).HasMaxLength(260).IsRequired();
                e.Property(x => x.ContentType).HasMaxLength(128).IsRequired();
                e.Property(x => x.Title).HasMaxLength(200);
                e.Property(x => x.Description).HasMaxLength(512);
                e.Property(x => x.PosterStorageKey).HasMaxLength(260);
                e.Property(x => x.PosterContentType).HasMaxLength(128);
                e.Property(x => x.Version).HasDefaultValue(1).IsConcurrencyToken();
                e.Property(x => x.Ordinal).HasDefaultValue(1);
                e.Property(x => x.CreatedUtc).HasDefaultValueSql("now() at time zone 'utc'");
                e.Property(x => x.UpdatedUtc).HasDefaultValueSql("now() at time zone 'utc'");
                e.HasIndex(x => new { x.ProjectId, x.Ordinal }).IsUnique();
                if (Database.IsSqlServer())
                {
                    e.Property(x => x.CreatedUtc).HasDefaultValueSql("GETUTCDATE()");
                    e.Property(x => x.UpdatedUtc).HasDefaultValueSql("GETUTCDATE()");
                }
                else if (!Database.IsNpgsql())
                {
                    e.Property(x => x.CreatedUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                    e.Property(x => x.UpdatedUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                }
            });

            builder.Entity<ProjectTot>(e =>
            {
                var statusBuilder = e.Property(x => x.Status)
                    .HasConversion<string>()
                    .HasMaxLength(32)
                    .IsRequired();

                statusBuilder.ValueGeneratedNever();
                e.Property(x => x.StartedOn).HasColumnType("date");
                e.Property(x => x.StartDatePrecision).HasConversion<int>().IsRequired();
                e.Property(x => x.CompletedOn).HasColumnType("date");
                e.Property(x => x.CompletionDatePrecision).HasConversion<int>().IsRequired();
                e.Property(x => x.MetDetails).HasMaxLength(2000);
                e.Property(x => x.MetCompletedOn).HasColumnType("date");
                e.Property(x => x.FirstProductionModelManufactured).IsRequired(false);
                e.Property(x => x.FirstProductionModelManufacturedOn).HasColumnType("date");
                e.Property(x => x.LastApprovedByUserId).HasMaxLength(450);
                e.HasIndex(x => x.ProjectId).IsUnique();
                e.HasOne(x => x.Project)
                    .WithOne(x => x.Tot)
                    .HasForeignKey<ProjectTot>(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
                e.HasOne(x => x.LastApprovedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.LastApprovedByUserId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<ProjectTotRequest>(e =>
            {
                ConfigureRowVersion(e);
                e.Property(x => x.ProposedStatus)
                    .HasConversion<string>()
                    .HasMaxLength(32)
                    .IsRequired();
                e.Property(x => x.DecisionState)
                    .HasConversion<string>()
                    .HasMaxLength(32)
                    .IsRequired();
                e.Property(x => x.ProposedMetDetails).HasMaxLength(2000);
                e.Property(x => x.ProposedStartDatePrecision).HasConversion<int>().IsRequired();
                e.Property(x => x.ProposedCompletionDatePrecision).HasConversion<int>().IsRequired();
                e.Property(x => x.ProposedMetCompletedOn).HasColumnType("date");
                e.Property(x => x.ProposedFirstProductionModelManufactured).IsRequired(false);
                e.Property(x => x.ProposedFirstProductionModelManufacturedOn).HasColumnType("date");
                e.Property(x => x.SubmittedByUserId).HasMaxLength(450).IsRequired();
                e.HasIndex(x => x.ProjectId).IsUnique();
                e.HasOne(x => x.Project)
                    .WithOne(x => x.TotRequest)
                    .HasForeignKey<ProjectTotRequest>(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
                e.HasOne(x => x.SubmittedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.SubmittedByUserId)
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.DecidedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.DecidedByUserId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<ProjectDocument>(e =>
            {
                ConfigureRowVersion(e);
                e.Property(x => x.ProjectId).IsRequired();
                e.Property(x => x.StageId).IsRequired(false);
                e.Property(x => x.RequestId).IsRequired(false);
                e.Property(x => x.Title).HasMaxLength(200).IsRequired();
                e.Property(x => x.Description).HasMaxLength(2000);
                e.Property(x => x.StorageKey).HasMaxLength(260).IsRequired();
                e.Property(x => x.OriginalFileName).HasMaxLength(260).IsRequired();
                e.Property(x => x.ContentType).HasMaxLength(128).IsRequired();
                e.Property(x => x.FileSize).IsRequired();
                e.Property(x => x.Status).HasConversion<string>()
                    .HasMaxLength(32)
                    .HasDefaultValue(ProjectDocumentStatus.Published)
                    .HasSentinel(ProjectDocumentStatus.Published)
                    .IsRequired();
                e.Property(x => x.FileStamp).HasDefaultValue(0).IsRequired();
                e.Property(x => x.DocRepoDocumentId).IsRequired(false);
                e.Property(x => x.OcrStatus)
                    .HasConversion<string>()
                    .HasMaxLength(32)
                    .HasDefaultValue(ProjectDocumentOcrStatus.None)
                    .HasSentinel(ProjectDocumentOcrStatus.None)
                    .IsRequired();
                e.Property(x => x.OcrFailureReason).HasMaxLength(1024);
                e.Property(x => x.OcrLastTriedUtc).IsRequired(false);
                e.Property(x => x.UploadedByUserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.IsArchived).HasDefaultValue(false);
                e.Property(x => x.ArchivedAtUtc).IsRequired(false);
                e.Property(x => x.ArchivedByUserId).HasMaxLength(450);
                e.HasIndex(x => new { x.ProjectId, x.StageId, x.IsArchived });
                e.HasIndex(x => x.ProjectId);
                e.HasIndex(x => new { x.ProjectId, x.TotId });
                e.HasIndex(x => x.DocRepoDocumentId);
                e.HasOne(x => x.Project)
                    .WithMany(x => x.Documents)
                    .HasForeignKey(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
                e.HasOne(x => x.Stage)
                    .WithMany()
                    .HasForeignKey(x => x.StageId)
                    .OnDelete(DeleteBehavior.SetNull);
                e.HasOne(x => x.Request)
                    .WithOne(x => x.Document)
                    .HasForeignKey<ProjectDocument>(x => x.RequestId)
                    .OnDelete(DeleteBehavior.SetNull);
                e.HasOne(x => x.DocRepoDocument)
                    .WithMany()
                    .HasForeignKey(x => x.DocRepoDocumentId)
                    .OnDelete(DeleteBehavior.SetNull);
                e.HasOne(x => x.Tot)
                    .WithMany()
                    .HasForeignKey(x => x.TotId)
                    .OnDelete(DeleteBehavior.SetNull);
                e.HasOne(x => x.UploadedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.UploadedByUserId)
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.ArchivedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.ArchivedByUserId)
                    .OnDelete(DeleteBehavior.SetNull);
                e.HasOne(x => x.DocumentText)
                    .WithOne(x => x.ProjectDocument)
                    .HasForeignKey<ProjectDocumentText>(x => x.ProjectDocumentId)
                    .OnDelete(DeleteBehavior.Cascade);

                if (Database.IsSqlServer())
                {
                    e.Property(x => x.UploadedAtUtc).HasDefaultValueSql("GETUTCDATE()");
                }
                else if (Database.IsNpgsql())
                {
                    e.Property(x => x.UploadedAtUtc).HasDefaultValueSql("now() at time zone 'utc'");
                    e.Property(x => x.SearchVector).HasColumnType("tsvector");
                }
                else
                {
                    e.Property(x => x.UploadedAtUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                    e.Ignore(x => x.SearchVector);
                }

                e.ToTable(tb =>
                {
                    tb.HasCheckConstraint("ck_projectdocuments_filesize", "\"FileSize\" >= 0");
                });
            });

            builder.Entity<ProjectDocumentText>(e =>
            {
                e.ToTable("ProjectDocumentTexts");
                e.Property(x => x.OcrText);

                if (Database.IsSqlServer())
                {
                    e.Property(x => x.OcrText).HasColumnType("nvarchar(max)");
                    e.Property(x => x.UpdatedAtUtc).HasDefaultValueSql("GETUTCDATE()");
                }
                else if (Database.IsNpgsql())
                {
                    e.Property(x => x.OcrText).HasColumnType("text");
                    e.Property(x => x.UpdatedAtUtc).HasDefaultValueSql("timezone('utc', now())");
                }
                else
                {
                    e.Property(x => x.OcrText).HasColumnType("text");
                    e.Property(x => x.UpdatedAtUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                }
            });

            builder.Entity<Notification>(e =>
            {
                e.Property(x => x.RecipientUserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.Kind)
                    .HasConversion<string>()
                    .HasMaxLength(64);
                e.Property(x => x.Module).HasMaxLength(64);
                e.Property(x => x.EventType).HasMaxLength(128);
                e.Property(x => x.ScopeType).HasMaxLength(64);
                e.Property(x => x.ScopeId).HasMaxLength(128);
                e.Property(x => x.ProjectId).IsRequired(false);
                e.Property(x => x.ActorUserId).HasMaxLength(450);
                e.Property(x => x.Fingerprint).HasMaxLength(128);
                e.Property(x => x.Route).HasMaxLength(2048);
                e.Property(x => x.Title).HasMaxLength(200);
                e.Property(x => x.Summary).HasMaxLength(2000);
                e.HasIndex(x => new { x.RecipientUserId, x.CreatedUtc, x.Id });
                e.HasIndex(x => new { x.RecipientUserId, x.SeenUtc, x.CreatedUtc });
                e.HasIndex(x => new { x.RecipientUserId, x.ReadUtc, x.CreatedUtc });
                var fingerprintIndex = e.HasIndex(x => new { x.RecipientUserId, x.Fingerprint })
                    .IsUnique();
                var sourceDispatchIndex = e.HasIndex(x => x.SourceDispatchId)
                    .IsUnique();

                if (Database.IsSqlServer())
                {
                    fingerprintIndex.HasFilter("[Fingerprint] IS NOT NULL");
                    sourceDispatchIndex.HasFilter("[SourceDispatchId] IS NOT NULL");
                    e.Property(x => x.CreatedUtc).HasDefaultValueSql("GETUTCDATE()");
                }
                else if (Database.IsNpgsql())
                {
                    fingerprintIndex.HasFilter("\"Fingerprint\" IS NOT NULL");
                    sourceDispatchIndex.HasFilter("\"SourceDispatchId\" IS NOT NULL");
                    e.Property(x => x.CreatedUtc).HasDefaultValueSql("now() at time zone 'utc'");
                }
                else
                {
                    fingerprintIndex.HasFilter("Fingerprint IS NOT NULL");
                    sourceDispatchIndex.HasFilter("SourceDispatchId IS NOT NULL");
                    e.Property(x => x.CreatedUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                }

                e.HasOne(x => x.SourceDispatch)
                    .WithOne()
                    .HasForeignKey<Notification>(x => x.SourceDispatchId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            builder.Entity<NotificationDispatch>(e =>
            {
                e.Property(x => x.RecipientUserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.Kind)
                    .HasConversion<string>()
                    .HasMaxLength(64)
                    .IsRequired();
                e.Property(x => x.Module).HasMaxLength(64);
                e.Property(x => x.EventType).HasMaxLength(128);
                e.Property(x => x.ScopeType).HasMaxLength(64);
                e.Property(x => x.ScopeId).HasMaxLength(128);
                e.Property(x => x.ProjectId).IsRequired(false);
                e.Property(x => x.ActorUserId).HasMaxLength(450);
                e.Property(x => x.Fingerprint).HasMaxLength(128);
                e.Property(x => x.Route).HasMaxLength(2048);
                e.Property(x => x.Title).HasMaxLength(200);
                e.Property(x => x.Summary).HasMaxLength(2000);
                e.Property(x => x.LockToken).HasMaxLength(64);

                var payloadProperty = e.Property(x => x.PayloadJson).IsRequired();

                if (Database.IsSqlServer())
                {
                    payloadProperty.HasColumnType("nvarchar(max)");
                }
                else if (Database.IsNpgsql())
                {
                    payloadProperty.HasColumnType("text");
                }
                e.Property(x => x.Error).HasMaxLength(2000);
                e.Property(x => x.AttemptCount).HasDefaultValue(0);
                e.HasIndex(x => x.DispatchedUtc);
                e.HasIndex(x => new { x.DispatchedUtc, x.DeadLetteredUtc, x.LockedUntilUtc });
                e.HasIndex(x => x.LockToken);
                e.HasIndex(x => new { x.RecipientUserId, x.Kind, x.DispatchedUtc });
                e.HasIndex(x => new { x.Module, x.EventType, x.DispatchedUtc });
                e.HasIndex(x => new { x.ScopeType, x.ScopeId, x.DispatchedUtc });
                e.HasIndex(x => new { x.ProjectId, x.DispatchedUtc });
                e.HasIndex(x => new { x.ActorUserId, x.DispatchedUtc });
                e.HasIndex(x => x.Fingerprint);
            });

            builder.Entity<ProjectDocumentRequest>(e =>
            {
                ConfigureRowVersion(e);
                e.Property(x => x.ProjectId).IsRequired();
                e.Property(x => x.StageId).IsRequired(false);
                e.Property(x => x.DocumentId).IsRequired(false);
                e.Property(x => x.TotId).IsRequired(false);
                e.Property(x => x.Title).HasMaxLength(200).IsRequired();
                e.Property(x => x.Description).HasMaxLength(2000);
                e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).HasDefaultValue(ProjectDocumentRequestStatus.Draft).IsRequired();
                e.Property(x => x.RequestType)
                    .HasConversion<string>()
                    .HasMaxLength(32)
                    .HasDefaultValue(ProjectDocumentRequestType.Upload)
                    .HasSentinel(ProjectDocumentRequestType.Upload)
                    .IsRequired();
                e.Property(x => x.TempStorageKey).HasMaxLength(260);
                e.Property(x => x.OriginalFileName).HasMaxLength(260);
                e.Property(x => x.ContentType).HasMaxLength(128);
                e.Property(x => x.FileSize).IsRequired(false);
                e.Property(x => x.RequestedByUserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.ReviewedByUserId).HasMaxLength(450);
                e.Property(x => x.ReviewedAtUtc).IsRequired(false);
                e.Property(x => x.ReviewerNote).HasMaxLength(2000);
                e.HasIndex(x => new { x.ProjectId, x.Status });
                e.HasIndex(x => x.ProjectId);
                e.HasIndex(x => new { x.ProjectId, x.TotId });
                e.HasOne(x => x.Project)
                    .WithMany()
                    .HasForeignKey(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
                e.HasOne(x => x.Stage)
                    .WithMany()
                    .HasForeignKey(x => x.StageId)
                    .OnDelete(DeleteBehavior.SetNull);
                e.HasOne(x => x.Document)
                    .WithOne(x => x.Request)
                    .HasForeignKey<ProjectDocumentRequest>(x => x.DocumentId)
                    .OnDelete(DeleteBehavior.SetNull);
                e.HasOne(x => x.Tot)
                    .WithMany()
                    .HasForeignKey(x => x.TotId)
                    .OnDelete(DeleteBehavior.SetNull);
                e.HasOne(x => x.RequestedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.RequestedByUserId)
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.ReviewedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.ReviewedByUserId)
                    .OnDelete(DeleteBehavior.SetNull);

                if (Database.IsSqlServer())
                {
                    e.Property(x => x.RequestedAtUtc).HasDefaultValueSql("GETUTCDATE()");
                }
                else if (Database.IsNpgsql())
                {
                    e.Property(x => x.RequestedAtUtc).HasDefaultValueSql("now() at time zone 'utc'");
                }
                else
                {
                    e.Property(x => x.RequestedAtUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                }

                var pendingForDocumentIndex = e.HasIndex(x => x.DocumentId)
                    .HasDatabaseName("ux_projectdocumentrequests_pending_document")
                    .IsUnique();

                if (Database.IsSqlServer())
                {
                    pendingForDocumentIndex.HasFilter("[DocumentId] IS NOT NULL AND [Status] IN ('Draft', 'Submitted')");
                }
                else if (Database.IsNpgsql())
                {
                    pendingForDocumentIndex.HasFilter("\"DocumentId\" IS NOT NULL AND \"Status\" IN ('Draft', 'Submitted')");
                }
                else
                {
                    pendingForDocumentIndex.HasFilter("DocumentId IS NOT NULL AND Status IN ('Draft', 'Submitted')");
                }
            });

            builder.Entity<ProjectPlanSnapshot>(e =>
            {
                e.HasIndex(x => new { x.ProjectId, x.TakenAt });
                e.Property(x => x.TakenByUserId).HasMaxLength(450).IsRequired();
                e.HasOne(x => x.Project)
                    .WithMany()
                    .HasForeignKey(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
                e.HasOne(x => x.TakenByUser)
                    .WithMany()
                    .HasForeignKey(x => x.TakenByUserId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<ProjectPlanSnapshotRow>(e =>
            {
                e.Property(x => x.StageCode).HasMaxLength(32).IsRequired();
                e.Property(x => x.PlannedStart).HasColumnType("date");
                e.Property(x => x.PlannedDue).HasColumnType("date");
                e.HasOne(x => x.Snapshot)
                    .WithMany(x => x.Rows)
                    .HasForeignKey(x => x.SnapshotId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<Status>(e =>
            {
                e.Property(x => x.Name).HasMaxLength(100).IsRequired();
                e.Property(x => x.SortOrder).IsRequired();
                e.HasIndex(x => x.Name).IsUnique();
                ConfigureRowVersion(e);
            });

            builder.Entity<Workflow>(e =>
            {
                e.Property(x => x.Name).HasMaxLength(100).IsRequired();
                ConfigureRowVersion(e);
            });

            builder.Entity<WorkflowStatus>(e =>
            {
                e.Property(x => x.Name).HasMaxLength(100).IsRequired();
                e.Property(x => x.SortOrder).IsRequired();
                e.HasOne(x => x.Workflow)
                    .WithMany(x => x.Statuses)
                    .HasForeignKey(x => x.WorkflowId)
                    .OnDelete(DeleteBehavior.Cascade);
                e.HasOne(x => x.Status)
                    .WithMany(x => x.WorkflowStatuses)
                    .HasForeignKey(x => x.StatusId)
                    .OnDelete(DeleteBehavior.Restrict);
                ConfigureRowVersion(e);

                if (Database.IsSqlServer())
                {
                    e.HasIndex(nameof(WorkflowStatus.Name), nameof(WorkflowStatus.WorkflowId))
                        .HasFilter("[Name] IS NOT NULL AND [WorkflowId] IS NOT NULL");
                }
                else if (Database.IsNpgsql())
                {
                    e.HasIndex(nameof(WorkflowStatus.Name), nameof(WorkflowStatus.WorkflowId))
                        .HasFilter("\"Name\" IS NOT NULL AND \"WorkflowId\" IS NOT NULL");
                }
                else
                {
                    e.HasIndex(x => new { x.Name, x.WorkflowId });
                }
            });

            builder.Entity<ProjectCategory>(e =>
            {
                ConfigureRowVersion(e);
                e.Property(x => x.Name).HasMaxLength(120).IsRequired();
                e.HasIndex(x => new { x.ParentId, x.Name }).IsUnique();
                e.Property(x => x.SortOrder).HasDefaultValue(0);
                e.Property(x => x.IsActive).HasDefaultValue(true);
                e.Property(x => x.CreatedByUserId).HasMaxLength(64).IsRequired();
                e.Property(x => x.CreatedAt);
                e.HasOne(x => x.Parent)
                    .WithMany(x => x.Children)
                    .HasForeignKey(x => x.ParentId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<TechnicalCategory>(e =>
            {
                ConfigureRowVersion(e);
                e.Property(x => x.Name).HasMaxLength(120).IsRequired();
                e.HasIndex(x => new { x.ParentId, x.Name }).IsUnique();
                e.Property(x => x.SortOrder).HasDefaultValue(0);
                e.Property(x => x.IsActive).HasDefaultValue(true);
                e.Property(x => x.CreatedByUserId).HasMaxLength(64).IsRequired();
                e.Property(x => x.CreatedAt);
                e.HasOne(x => x.Parent)
                    .WithMany(x => x.Children)
                    .HasForeignKey(x => x.ParentId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            // SECTION: Project type lookup
            builder.Entity<ProjectType>(e =>
            {
                ConfigureRowVersion(e);
                e.Property(x => x.Name).HasMaxLength(200).IsRequired();
                e.HasIndex(x => x.Name);
                e.Property(x => x.SortOrder).HasDefaultValue(0);
                e.Property(x => x.IsActive).HasDefaultValue(true);
            });

            builder.Entity<SponsoringUnit>(e =>
            {
                ConfigureRowVersion(e);
                e.Property(x => x.Name).HasMaxLength(200).IsRequired();
                e.HasIndex(x => x.Name).IsUnique();
                e.Property(x => x.IsActive).HasDefaultValue(true);
                e.Property(x => x.SortOrder).HasDefaultValue(0);

                if (Database.IsSqlServer())
                {
                    e.Property(x => x.CreatedUtc).HasDefaultValueSql("GETUTCDATE()");
                    e.Property(x => x.UpdatedUtc).HasDefaultValueSql("GETUTCDATE()");
                }
                else if (Database.IsNpgsql())
                {
                    e.Property(x => x.CreatedUtc).HasDefaultValueSql("now() at time zone 'utc'");
                    e.Property(x => x.UpdatedUtc).HasDefaultValueSql("now() at time zone 'utc'");
                }
                else
                {
                    e.Property(x => x.CreatedUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                    e.Property(x => x.UpdatedUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                }
            });

            builder.Entity<LineDirectorate>(e =>
            {
                ConfigureRowVersion(e);
                e.Property(x => x.Name).HasMaxLength(200).IsRequired();
                e.HasIndex(x => x.Name).IsUnique();
                e.Property(x => x.IsActive).HasDefaultValue(true);
                e.Property(x => x.SortOrder).HasDefaultValue(0);

                if (Database.IsSqlServer())
                {
                    e.Property(x => x.CreatedUtc).HasDefaultValueSql("GETUTCDATE()");
                    e.Property(x => x.UpdatedUtc).HasDefaultValueSql("GETUTCDATE()");
                }
                else if (Database.IsNpgsql())
                {
                    e.Property(x => x.CreatedUtc).HasDefaultValueSql("now() at time zone 'utc'");
                    e.Property(x => x.UpdatedUtc).HasDefaultValueSql("now() at time zone 'utc'");
                }
                else
                {
                    e.Property(x => x.CreatedUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                    e.Property(x => x.UpdatedUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                }
            });

            builder.Entity<ProjectMetaChangeRequest>(e =>
            {
                e.Property(x => x.ChangeType).HasMaxLength(64).IsRequired();
                e.Property(x => x.Payload).IsRequired();
                e.Property(x => x.RequestNote).HasMaxLength(1024);
                e.Property(x => x.DecisionStatus).HasMaxLength(32).IsRequired();
                e.Property(x => x.DecisionNote).HasMaxLength(1024);
                e.Property(x => x.RequestedByUserId).HasMaxLength(450);
                e.Property(x => x.DecidedByUserId).HasMaxLength(450);
                e.Property(x => x.RequestedOnUtc).IsRequired();
                e.Property(x => x.OriginalName).HasMaxLength(100).IsRequired();
                e.Property(x => x.OriginalDescription).HasMaxLength(ProjectFieldLimits.DescriptionMaxLength);
                e.Property(x => x.OriginalCaseFileNumber).HasMaxLength(50);
                e.Property(x => x.OriginalRowVersion).HasMaxLength(8);
                // SECTION: Project type and build flag snapshot
                e.Property(x => x.OriginalIsBuild).HasDefaultValue(false);
                e.HasOne(x => x.Project)
                    .WithMany()
                    .HasForeignKey(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
                e.HasOne<TechnicalCategory>()
                    .WithMany()
                    .HasForeignKey(x => x.TechnicalCategoryId)
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasIndex(x => x.TechnicalCategoryId);

                if (Database.IsSqlServer())
                {
                    e.HasIndex(x => x.ProjectId)
                        .HasDatabaseName("ux_projectmetachangerequests_pending")
                        .HasFilter("[DecisionStatus] = 'Pending'")
                        .IsUnique();
                }
                else if (Database.IsNpgsql())
                {
                    e.HasIndex(x => x.ProjectId)
                        .HasDatabaseName("ux_projectmetachangerequests_pending")
                        .HasFilter("\"DecisionStatus\" = 'Pending'")
                        .IsUnique();
                }
                else
                {
                    e.HasIndex(x => x.ProjectId);
                }
            });

            // SECTION: ARPP / PPP document register
            builder.Entity<ArppIssue>(entity =>
            {
                entity.ToTable("ArppIssues", table =>
                {
                    table.HasCheckConstraint(
                        "CK_ArppIssues_FinancialYearStart",
                        "\"FinancialYearStart\" BETWEEN 2000 AND 9998");
                    table.HasCheckConstraint(
                        "CK_ArppIssues_IssueSequence",
                        "\"IssueSequence\" >= 0");
                    table.HasCheckConstraint(
                        "CK_ArppIssues_KindSequence",
                        "(\"Kind\" = 1 AND \"IssueSequence\" = 0) OR (\"Kind\" IN (2, 3) AND \"IssueSequence\" > 0)");
                    table.HasCheckConstraint(
                        "CK_ArppIssues_VerificationState",
                        "(NOT \"IsVerified\" AND \"VerifiedAtUtc\" IS NULL AND \"VerifiedByUserId\" IS NULL AND \"VerificationNote\" IS NULL) OR " +
                        "(\"IsVerified\" AND \"VerifiedAtUtc\" IS NOT NULL AND length(btrim(\"VerifiedByUserId\")) > 0)");
                });

                ConfigureRowVersion(entity);
                entity.HasKey(x => x.Id);
                entity.Property(x => x.FinancialYearStart).IsRequired();
                entity.Property(x => x.Kind).HasConversion<int>().IsRequired();
                entity.Property(x => x.IssueSequence).IsRequired();
                entity.Property(x => x.Name).HasMaxLength(300).IsRequired();
                entity.Property(x => x.IssueDate).HasColumnType("date").IsRequired();
                entity.Property(x => x.IsVerified).HasDefaultValue(false).IsRequired();
                entity.Property(x => x.VerifiedAtUtc).HasColumnType("timestamp with time zone");
                entity.Property(x => x.VerifiedByUserId).HasMaxLength(450);
                entity.Property(x => x.VerificationNote).HasMaxLength(500);
                entity.Property(x => x.CreatedAtUtc).HasColumnType("timestamp with time zone").IsRequired();
                entity.Property(x => x.UpdatedAtUtc).HasColumnType("timestamp with time zone").IsRequired();
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450).IsRequired();
                entity.Property(x => x.UpdatedByUserId).HasMaxLength(450).IsRequired();

                entity.HasIndex(x => new { x.FinancialYearStart, x.Kind, x.IssueSequence })
                    .HasDatabaseName("UX_ArppIssues_FinancialYear_Sequence")
                    .IsUnique();
                entity.HasIndex(x => new { x.FinancialYearStart, x.IssueDate });
                entity.HasIndex(x => x.IsVerified);
            });

            builder.Entity<ArppEntry>(entity =>
            {
                entity.ToTable("ArppEntries", table =>
                {
                    table.HasCheckConstraint(
                        "CK_ArppEntries_SortOrder",
                        "\"SortOrder\" >= 0");
                    table.HasCheckConstraint(
                        "CK_ArppEntries_IpaCost",
                        "\"IpaCost\" >= 0");
                    table.HasCheckConstraint(
                        "CK_ArppEntries_Category",
                        "\"Category\" IN (1, 2, 3, 4)");
                    table.HasCheckConstraint(
                        "CK_ArppEntries_RequiredText",
                        "length(btrim(\"ProjectReference\")) > 0 AND " +
                        "length(btrim(\"Cfa\")) > 0 AND " +
                        "length(btrim(\"Fund\")) > 0 AND " +
                        "length(btrim(\"DfpdsSchedule\")) > 0");
                    table.HasCheckConstraint(
                        "CK_ArppEntries_IssuedIdentifiers",
                        "(\"Category\" = 4 AND \"SerialNumber\" IS NULL AND \"PppNumber\" IS NULL) OR " +
                        "(\"Category\" IN (1, 2, 3) AND \"SerialNumber\" IS NOT NULL AND length(btrim(\"SerialNumber\")) > 0 AND " +
                        "(\"PppNumber\" IS NULL OR length(btrim(\"PppNumber\")) > 0))");
                });

                ConfigureRowVersion(entity);
                entity.HasKey(x => x.Id);
                entity.Property(x => x.SortOrder).IsRequired();
                entity.Property(x => x.SerialNumber).HasMaxLength(64);
                entity.Property(x => x.PppNumber).HasMaxLength(160);
                entity.Property(x => x.ProjectReference).HasMaxLength(300).IsRequired();
                entity.Property(x => x.Category).HasConversion<int>().IsRequired();
                entity.Property(x => x.IpaCost).HasColumnType("numeric(18,2)").IsRequired();
                entity.Property(x => x.CfaOptionId);
                entity.Property(x => x.Cfa).HasMaxLength(200).IsRequired();
                entity.Property(x => x.FundOptionId);
                entity.Property(x => x.Fund).HasMaxLength(120).IsRequired();
                entity.Property(x => x.DfpdsScheduleId);
                entity.Property(x => x.DfpdsSchedule).HasMaxLength(120).IsRequired();
                entity.Property(x => x.CreatedAtUtc).HasColumnType("timestamp with time zone").IsRequired();
                entity.Property(x => x.UpdatedAtUtc).HasColumnType("timestamp with time zone").IsRequired();
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450).IsRequired();
                entity.Property(x => x.UpdatedByUserId).HasMaxLength(450).IsRequired();

                entity.HasIndex(x => new { x.ArppIssueId, x.SortOrder });
                entity.HasIndex(x => x.ProjectId);
                entity.HasIndex(x => x.CfaOptionId);
                entity.HasIndex(x => x.FundOptionId);
                entity.HasIndex(x => x.DfpdsScheduleId);

                var linkedProjectPerIssue = entity
                    .HasIndex(x => new { x.ArppIssueId, x.ProjectId })
                    .HasDatabaseName("UX_ArppEntries_Issue_Project")
                    .IsUnique();

                if (Database.IsNpgsql())
                {
                    linkedProjectPerIssue.HasFilter("\"ProjectId\" IS NOT NULL");
                }
                else if (Database.IsSqlServer())
                {
                    linkedProjectPerIssue.HasFilter("[ProjectId] IS NOT NULL");
                }
                else
                {
                    linkedProjectPerIssue.HasFilter("ProjectId IS NOT NULL");
                }

                entity.HasOne(x => x.Issue)
                    .WithMany(x => x.Entries)
                    .HasForeignKey(x => x.ArppIssueId)
                    .OnDelete(DeleteBehavior.Cascade);

                entity.HasOne(x => x.Project)
                    .WithMany()
                    .HasForeignKey(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.SetNull);

                entity.HasOne(x => x.CfaOption)
                    .WithMany(x => x.Entries)
                    .HasForeignKey(x => x.CfaOptionId)
                    .OnDelete(DeleteBehavior.SetNull);

                entity.HasOne(x => x.FundOption)
                    .WithMany(x => x.Entries)
                    .HasForeignKey(x => x.FundOptionId)
                    .OnDelete(DeleteBehavior.SetNull);

                entity.HasOne(x => x.DfpdsScheduleOption)
                    .WithMany(x => x.Entries)
                    .HasForeignKey(x => x.DfpdsScheduleId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            builder.Entity<ArppCfaOption>(entity =>
            {
                entity.ToTable("ArppCfaOptions", table =>
                {
                    table.HasCheckConstraint("CK_ArppCfaOptions_Name", "length(btrim(\"Name\")) > 0");
                    table.HasCheckConstraint("CK_ArppCfaOptions_SortOrder", "\"SortOrder\" >= 0");
                });
                ConfigureRowVersion(entity);
                entity.HasKey(x => x.Id);
                entity.Property(x => x.Name).HasMaxLength(200).IsRequired();
                entity.Property(x => x.NormalizedName).HasMaxLength(200).IsRequired();
                entity.Property(x => x.IsActive).HasDefaultValue(true).IsRequired();
                entity.Property(x => x.SortOrder).IsRequired();
                entity.Property(x => x.CreatedAtUtc).HasColumnType("timestamp with time zone").IsRequired();
                entity.Property(x => x.UpdatedAtUtc).HasColumnType("timestamp with time zone").IsRequired();
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450).IsRequired();
                entity.Property(x => x.UpdatedByUserId).HasMaxLength(450).IsRequired();
                entity.HasIndex(x => x.NormalizedName).IsUnique();
                entity.HasIndex(x => new { x.IsActive, x.SortOrder, x.Name });
            });

            builder.Entity<ArppFundOption>(entity =>
            {
                entity.ToTable("ArppFundOptions", table =>
                {
                    table.HasCheckConstraint("CK_ArppFundOptions_Name", "length(btrim(\"Name\")) > 0");
                    table.HasCheckConstraint("CK_ArppFundOptions_SortOrder", "\"SortOrder\" >= 0");
                });
                ConfigureRowVersion(entity);
                entity.HasKey(x => x.Id);
                entity.Property(x => x.Name).HasMaxLength(120).IsRequired();
                entity.Property(x => x.NormalizedName).HasMaxLength(120).IsRequired();
                entity.Property(x => x.IsActive).HasDefaultValue(true).IsRequired();
                entity.Property(x => x.SortOrder).IsRequired();
                entity.Property(x => x.CreatedAtUtc).HasColumnType("timestamp with time zone").IsRequired();
                entity.Property(x => x.UpdatedAtUtc).HasColumnType("timestamp with time zone").IsRequired();
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450).IsRequired();
                entity.Property(x => x.UpdatedByUserId).HasMaxLength(450).IsRequired();
                entity.HasIndex(x => x.NormalizedName).IsUnique();
                entity.HasIndex(x => new { x.IsActive, x.SortOrder, x.Name });
            });

            builder.Entity<ArppDfpdsSchedule>(entity =>
            {
                entity.ToTable("ArppDfpdsSchedules", table =>
                {
                    table.HasCheckConstraint("CK_ArppDfpdsSchedules_Code", "length(btrim(\"Code\")) > 0");
                    table.HasCheckConstraint("CK_ArppDfpdsSchedules_SortOrder", "\"SortOrder\" >= 0");
                });
                ConfigureRowVersion(entity);
                entity.HasKey(x => x.Id);
                entity.Property(x => x.Code).HasMaxLength(120).IsRequired();
                entity.Property(x => x.NormalizedCode).HasMaxLength(120).IsRequired();
                entity.Property(x => x.Description).HasMaxLength(300);
                entity.Property(x => x.IsActive).HasDefaultValue(true).IsRequired();
                entity.Property(x => x.SortOrder).IsRequired();
                entity.Property(x => x.CreatedAtUtc).HasColumnType("timestamp with time zone").IsRequired();
                entity.Property(x => x.UpdatedAtUtc).HasColumnType("timestamp with time zone").IsRequired();
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450).IsRequired();
                entity.Property(x => x.UpdatedByUserId).HasMaxLength(450).IsRequired();
                entity.HasIndex(x => x.NormalizedCode).IsUnique();
                entity.HasIndex(x => new { x.IsActive, x.SortOrder, x.Code });
            });

            builder.Entity<ArppPublishedIssue>(entity =>
            {
                entity.ToTable("ArppPublishedIssues", table =>
                {
                    table.HasCheckConstraint("CK_ArppPublishedIssues_RevisionNumber", "\"RevisionNumber\" > 0");
                    table.HasCheckConstraint("CK_ArppPublishedIssues_FinancialYearStart", "\"FinancialYearStart\" BETWEEN 2000 AND 9998");
                    table.HasCheckConstraint("CK_ArppPublishedIssues_IssueSequence", "\"IssueSequence\" >= 0");
                    table.HasCheckConstraint(
                        "CK_ArppPublishedIssues_KindSequence",
                        "(\"Kind\" = 1 AND \"IssueSequence\" = 0) OR (\"Kind\" IN (2, 3) AND \"IssueSequence\" > 0)");
                    table.HasCheckConstraint("CK_ArppPublishedIssues_PdfContentType", "\"AttachmentContentType\" = 'application/pdf'");
                    table.HasCheckConstraint("CK_ArppPublishedIssues_AttachmentSize", "\"AttachmentSizeBytes\" > 0");
                    table.HasCheckConstraint("CK_ArppPublishedIssues_AttachmentSha256", "length(\"AttachmentSha256\") = 64");
                });

                entity.HasKey(x => x.ArppIssueId);
                entity.Property(x => x.RevisionNumber).IsRequired();
                entity.Property(x => x.FinancialYearStart).IsRequired();
                entity.Property(x => x.Kind).HasConversion<int>().IsRequired();
                entity.Property(x => x.IssueSequence).IsRequired();
                entity.Property(x => x.Name).HasMaxLength(300).IsRequired();
                entity.Property(x => x.IssueDate).HasColumnType("date").IsRequired();
                entity.Property(x => x.PublishedAtUtc).HasColumnType("timestamp with time zone").IsRequired();
                entity.Property(x => x.PublishedByUserId).HasMaxLength(450).IsRequired();
                entity.Property(x => x.AttachmentStorageKey).HasMaxLength(500).IsRequired();
                entity.Property(x => x.AttachmentOriginalFileName).HasMaxLength(260).IsRequired();
                entity.Property(x => x.AttachmentContentType).HasMaxLength(100).IsRequired();
                entity.Property(x => x.AttachmentSizeBytes).IsRequired();
                entity.Property(x => x.AttachmentSha256).HasMaxLength(64).IsRequired();

                entity.HasIndex(x => new { x.FinancialYearStart, x.IssueSequence });
                entity.HasIndex(x => x.PublishedAtUtc);
                entity.HasIndex(x => x.AttachmentStorageKey);

                entity.HasOne(x => x.Issue)
                    .WithOne(x => x.PublishedSnapshot)
                    .HasForeignKey<ArppPublishedIssue>(x => x.ArppIssueId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ArppPublishedEntry>(entity =>
            {
                entity.ToTable("ArppPublishedEntries", table =>
                {
                    table.HasCheckConstraint("CK_ArppPublishedEntries_SortOrder", "\"SortOrder\" >= 0");
                    table.HasCheckConstraint("CK_ArppPublishedEntries_SourceEntryId", "\"SourceEntryId\" > 0");
                    table.HasCheckConstraint("CK_ArppPublishedEntries_IpaCost", "\"IpaCost\" >= 0");
                    table.HasCheckConstraint("CK_ArppPublishedEntries_Category", "\"Category\" IN (1, 2, 3, 4)");
                    table.HasCheckConstraint(
                        "CK_ArppPublishedEntries_RequiredText",
                        "length(btrim(\"ProjectReference\")) > 0 AND " +
                        "length(btrim(\"Cfa\")) > 0 AND " +
                        "length(btrim(\"Fund\")) > 0 AND " +
                        "length(btrim(\"DfpdsSchedule\")) > 0");
                    table.HasCheckConstraint(
                        "CK_ArppPublishedEntries_IssuedIdentifiers",
                        "(\"Category\" = 4 AND \"SerialNumber\" IS NULL AND \"PppNumber\" IS NULL) OR " +
                        "(\"Category\" IN (1, 2, 3) AND \"SerialNumber\" IS NOT NULL AND length(btrim(\"SerialNumber\")) > 0 AND " +
                        "(\"PppNumber\" IS NULL OR length(btrim(\"PppNumber\")) > 0))");
                });

                entity.HasKey(x => x.Id);
                entity.Property(x => x.SourceEntryId).IsRequired();
                entity.Property(x => x.SortOrder).IsRequired();
                entity.Property(x => x.SerialNumber).HasMaxLength(64);
                entity.Property(x => x.PppNumber).HasMaxLength(160);
                entity.Property(x => x.ProjectReference).HasMaxLength(300).IsRequired();
                entity.Property(x => x.Category).HasConversion<int>().IsRequired();
                entity.Property(x => x.IpaCost).HasColumnType("numeric(18,2)").IsRequired();
                entity.Property(x => x.Cfa).HasMaxLength(200).IsRequired();
                entity.Property(x => x.Fund).HasMaxLength(120).IsRequired();
                entity.Property(x => x.DfpdsSchedule).HasMaxLength(120).IsRequired();

                entity.HasIndex(x => new { x.ArppIssueId, x.SortOrder });
                entity.HasIndex(x => x.SourceEntryId).IsUnique();
                entity.HasIndex(x => x.ProjectId);

                var linkedProjectPerPublishedIssue = entity
                    .HasIndex(x => new { x.ArppIssueId, x.ProjectId })
                    .HasDatabaseName("UX_ArppPublishedEntries_Issue_Project")
                    .IsUnique();

                if (Database.IsNpgsql())
                {
                    linkedProjectPerPublishedIssue.HasFilter("\"ProjectId\" IS NOT NULL");
                }
                else if (Database.IsSqlServer())
                {
                    linkedProjectPerPublishedIssue.HasFilter("[ProjectId] IS NOT NULL");
                }
                else
                {
                    linkedProjectPerPublishedIssue.HasFilter("ProjectId IS NOT NULL");
                }

                entity.HasOne(x => x.PublishedIssue)
                    .WithMany(x => x.Entries)
                    .HasForeignKey(x => x.ArppIssueId)
                    .OnDelete(DeleteBehavior.Cascade);

                entity.HasOne(x => x.Project)
                    .WithMany()
                    .HasForeignKey(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            builder.Entity<ArppAttachment>(entity =>
            {
                entity.ToTable("ArppAttachments", table =>
                {
                    table.HasCheckConstraint(
                        "CK_ArppAttachments_SizeBytes",
                        "\"SizeBytes\" > 0");
                    table.HasCheckConstraint(
                        "CK_ArppAttachments_PdfContentType",
                        "\"ContentType\" = 'application/pdf'");
                    table.HasCheckConstraint(
                        "CK_ArppAttachments_Sha256",
                        "length(\"Sha256\") = 64");
                });

                ConfigureRowVersion(entity);
                entity.HasKey(x => x.Id);
                entity.Property(x => x.StorageKey).HasMaxLength(500).IsRequired();
                entity.Property(x => x.OriginalFileName).HasMaxLength(260).IsRequired();
                entity.Property(x => x.ContentType).HasMaxLength(100).IsRequired();
                entity.Property(x => x.SizeBytes).IsRequired();
                entity.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
                entity.Property(x => x.UploadedByUserId).HasMaxLength(450).IsRequired();
                entity.Property(x => x.UploadedAtUtc).HasColumnType("timestamp with time zone").IsRequired();

                entity.HasIndex(x => x.ArppIssueId)
                    .HasDatabaseName("UX_ArppAttachments_Issue")
                    .IsUnique();
                entity.HasIndex(x => x.Sha256);

                entity.HasOne(x => x.Issue)
                    .WithOne(x => x.Attachment)
                    .HasForeignKey<ArppAttachment>(x => x.ArppIssueId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            void ConfigureMoneyFact<T>(EntityTypeBuilder<T> entityBuilder, string amountColumn, string checkName)
                where T : ProjectFactBase
            {
                ConfigureRowVersion(entityBuilder);
                entityBuilder.Property(x => x.ProjectId).IsRequired();
                entityBuilder.Property(x => x.CreatedByUserId).HasMaxLength(64).IsRequired();
                entityBuilder.Property(amountColumn).HasColumnType("decimal(18,2)");
                entityBuilder.HasIndex(x => x.ProjectId);
                entityBuilder.HasOne<Project>()
                    .WithMany()
                    .HasForeignKey(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
                entityBuilder.ToTable(tb =>
                {
                    tb.HasCheckConstraint(checkName, $"\"{amountColumn}\" >= 0");
                });
            }

            if (Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
            {
                // SQLite uses the SQL-standard trim function for the same
                // nonblank constraints that PostgreSQL expresses with btrim.
                // SQLite cannot order DateTimeOffset directly. Store instants in
                // UTC DateTime form so relational ordering and expiry comparisons
                // retain their chronological meaning regardless of input offset.
                var offsetConverter = new ValueConverter<DateTimeOffset, DateTime>(
                    value => value.UtcDateTime,
                    value => new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)));
                var nullableOffsetConverter = new ValueConverter<DateTimeOffset?, DateTime?>(
                    value => value.HasValue ? value.Value.UtcDateTime : (DateTime?)null,
                    value => value.HasValue
                        ? new DateTimeOffset(DateTime.SpecifyKind(value.Value, DateTimeKind.Utc))
                        : (DateTimeOffset?)null);

                foreach (var entityType in builder.Model.GetEntityTypes())
                {
                    foreach (var property in entityType.GetProperties())
                    {
                        if (property.GetValueConverter() is null)
                        {
                            if (property.ClrType == typeof(DateTimeOffset))
                                property.SetValueConverter(offsetConverter);
                            else if (property.ClrType == typeof(DateTimeOffset?))
                                property.SetValueConverter(nullableOffsetConverter);
                        }

                        if (property.GetDefaultValueSql() == "now() at time zone 'utc'")
                        {
                            property.SetDefaultValueSql("CURRENT_TIMESTAMP");
                        }
                    }

                    foreach (var constraint in entityType.GetCheckConstraints().ToArray())
                    {
                        builder.Entity(entityType.Name).ToTable(table => table.HasCheckConstraint(
                            constraint.ModelName, constraint.Sql.Replace("btrim(", "trim(", StringComparison.Ordinal)));
                    }
                }
            }

            if (!Database.IsNpgsql())
            {
                var dateOnlyConverter = new ValueConverter<DateOnly, DateTime>(
                    static date => date.ToDateTime(TimeOnly.MinValue),
                    static dateTime => DateOnly.FromDateTime(dateTime));

                var nullableDateOnlyConverter = new ValueConverter<DateOnly?, DateTime?>(
                    static date => date.HasValue ? date.Value.ToDateTime(TimeOnly.MinValue) : null,
                    static dateTime => dateTime.HasValue ? DateOnly.FromDateTime(dateTime.Value) : null);

                var dateOnlyComparer = new ValueComparer<DateOnly>(
                    static (left, right) => left.DayNumber == right.DayNumber,
                    static date => date.GetHashCode(),
                    static date => DateOnly.FromDayNumber(date.DayNumber));

                var nullableDateOnlyComparer = new ValueComparer<DateOnly?>(
                static (left, right) =>
                    left.HasValue && right.HasValue
                        ? left.Value.DayNumber == right.Value.DayNumber
                        : left.HasValue == right.HasValue,
                    static date => date.HasValue ? date.Value.GetHashCode() : 0,
                    static date => date.HasValue ? DateOnly.FromDayNumber(date.Value.DayNumber) : (DateOnly?)null);

                foreach (var entityType in builder.Model.GetEntityTypes())
                {
                    foreach (var property in entityType.GetProperties())
                    {
                        if (property.ClrType == typeof(DateOnly))
                        {
                            property.SetValueConverter(dateOnlyConverter);
                            property.SetValueComparer(dateOnlyComparer);
                            property.SetColumnType("date");
                        }
                        else if (property.ClrType == typeof(DateOnly?))
                        {
                            property.SetValueConverter(nullableDateOnlyConverter);
                            property.SetValueComparer(nullableDateOnlyComparer);
                            property.SetColumnType("date");
                        }
                    }
                }
            }

            ConfigureMoneyFact(builder.Entity<ProjectIpaFact>(), nameof(ProjectIpaFact.IpaCost), "ck_ipafact_amount");
            ConfigureMoneyFact(builder.Entity<ProjectAonFact>(), nameof(ProjectAonFact.AonCost), "ck_aonfact_amount");
            ConfigureMoneyFact(builder.Entity<ProjectBenchmarkFact>(), nameof(ProjectBenchmarkFact.BenchmarkCost), "ck_bmfact_amount");
            ConfigureMoneyFact(builder.Entity<ProjectCommercialFact>(), nameof(ProjectCommercialFact.L1Cost), "ck_l1fact_amount");
            ConfigureMoneyFact(builder.Entity<ProjectPncFact>(), nameof(ProjectPncFact.PncCost), "ck_pncfact_amount");

            builder.Entity<ProjectSowFact>(e =>
            {
                ConfigureRowVersion(e);
                e.Property(x => x.ProjectId).IsRequired();
                e.Property(x => x.CreatedByUserId).HasMaxLength(64).IsRequired();
                e.Property(x => x.SponsoringUnit).HasMaxLength(200).IsRequired();
                e.Property(x => x.SponsoringLineDirectorate).HasMaxLength(200).IsRequired();
                e.HasIndex(x => x.ProjectId);
                e.HasOne<Project>()
                    .WithMany()
                    .HasForeignKey(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ProjectSupplyOrderFact>(e =>
            {
                ConfigureRowVersion(e);
                e.Property(x => x.ProjectId).IsRequired();
                e.Property(x => x.CreatedByUserId).HasMaxLength(64).IsRequired();
                e.HasIndex(x => x.ProjectId);
                e.Property(x => x.SupplyOrderDate).HasColumnType("date");
                e.HasOne<Project>()
                    .WithMany()
                    .HasForeignKey(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            // SECTION: Completed project cost and proliferation tables
            builder.Entity<ProjectProductionCostFact>(e =>
            {
                e.HasKey(x => x.ProjectId);
                e.Property(x => x.ApproxProductionCost).HasColumnType("numeric(18,2)");
                e.Property(x => x.Remarks).HasMaxLength(500);
                e.Property(x => x.UpdatedByUserId).HasMaxLength(64).IsRequired();
                e.HasOne(x => x.Project)
                    .WithOne()
                    .HasForeignKey<ProjectProductionCostFact>(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ProjectLppRecord>(e =>
            {
                e.HasIndex(x => new { x.ProjectId, x.LppDate, x.CreatedAtUtc });
                e.Property(x => x.LppAmount).HasColumnType("numeric(18,2)");
                e.Property(x => x.SupplyOrderNumber).HasMaxLength(64);
                e.Property(x => x.Remarks).HasMaxLength(500);
                e.Property(x => x.CreatedByUserId).HasMaxLength(64).IsRequired();
                e.HasOne(x => x.Project)
                    .WithMany()
                    .HasForeignKey(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
                e.HasOne(x => x.ProjectDocument)
                    .WithMany()
                    .HasForeignKey(x => x.ProjectDocumentId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            builder.Entity<ProjectTechStatus>(e =>
            {
                e.HasKey(x => x.ProjectId);
                e.Property(x => x.TechStatus)
                    .HasMaxLength(32)
                    .HasDefaultValue(ProjectTechStatusCodes.Current)
                    .IsRequired();
                e.Property(x => x.NotAvailableReason).HasMaxLength(500);
                e.Property(x => x.ProliferationRemarks).HasMaxLength(500);
                e.Property(x => x.Remarks).HasMaxLength(500);
                e.Property(x => x.MarkedByUserId).HasMaxLength(64).IsRequired();
                e.HasOne(x => x.Project)
                    .WithOne()
                    .HasForeignKey<ProjectTechStatus>(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
                e.ToTable(tb =>
                {
                    tb.HasCheckConstraint(
                        "ck_projecttechstatus_code",
                        $"\"TechStatus\" IN ('{ProjectTechStatusCodes.Current}', '{ProjectTechStatusCodes.Outdated}', '{ProjectTechStatusCodes.Obsolete}')");
                });
            });

            builder.Entity<AuditLog>(e =>
            {
                e.HasIndex(x => x.TimeUtc);
                e.HasIndex(x => x.Action);
                e.HasIndex(x => x.UserId);
                e.HasIndex(x => new { x.UserId, x.TimeUtc });
                e.HasIndex(x => x.Level);
                e.HasIndex(x => x.UserName);
                e.HasIndex(x => x.Ip);
                e.Property(x => x.Level).HasMaxLength(16);
                e.Property(x => x.Action).HasMaxLength(64);
                e.Property(x => x.Message).HasMaxLength(1024);
            });

            builder.Entity<TodoItem>(e =>
            {
                e.Property<uint>("xmin").IsRowVersion();
                e.HasIndex(x => new { x.OwnerId, x.Status, x.IsPinned, x.DueAtUtc });
                e.HasIndex(x => new { x.OwnerId, x.OrderIndex });
                e.HasIndex(x => x.DeletedUtc);
                e.Property(x => x.Title).IsRequired().HasMaxLength(160);
                e.Property(x => x.Priority).ValueGeneratedNever();
                e.Property(x => x.Status).HasDefaultValue(TodoStatus.Open);
                e.Property(x => x.IsPinned).HasDefaultValue(false);
                e.Property(x => x.OrderIndex).HasDefaultValue(0);
            });

            builder.Entity<ActionTaskItem>(e =>
            {
                // SECTION: Optimistic concurrency token mapping for action tasks
                ConfigureRowVersion(e);
                e.HasIndex(x => new { x.AssignedToUserId, x.Status });
                e.HasIndex(x => new { x.DueDate, x.Status });
                e.HasIndex(x => x.SprintId);
                e.HasIndex(x => x.IsDeleted);
                e.Property(x => x.Title).IsRequired().HasMaxLength(200);
                e.Property(x => x.Description).IsRequired().HasMaxLength(4000);
                e.Property(x => x.CreatedByUserId).IsRequired().HasMaxLength(450);
                e.Property(x => x.AssignedToUserId).IsRequired().HasMaxLength(450);
                e.Property(x => x.CreatedByRole).IsRequired().HasMaxLength(64);
                e.Property(x => x.AssignedToRole).IsRequired().HasMaxLength(64);
                e.Property(x => x.Priority).IsRequired().HasMaxLength(24);
                e.Property(x => x.Status).IsRequired().HasMaxLength(32);
                // SECTION: Closure authority metadata is optional for pre-existing open tasks.
                e.Property(x => x.ClosedByUserId).HasMaxLength(450);
                e.Property(x => x.ClosureRemarks).HasMaxLength(2000);
                // SECTION: Action task due dates are stored as date-only values
                e.Property(x => x.DueDate).HasColumnType("date");
                e.Property(x => x.IsDeleted).HasDefaultValue(false);
                // SECTION: Optional sprint link; null SprintId keeps a task in backlog
                e.HasOne(x => x.Sprint)
                    .WithMany(x => x.Tasks)
                    .HasForeignKey(x => x.SprintId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<ActionSprint>(e =>
            {
                // SECTION: Optimistic concurrency token mapping for action sprints
                ConfigureRowVersion(e);

                // SECTION: Sprint indexing strategy
                e.HasIndex(x => x.Status);
                e.HasIndex(x => new { x.StartDate, x.EndDate });
                e.HasIndex(x => x.IsDeleted);

                // SECTION: Sprint field constraints
                e.Property(x => x.Name).IsRequired().HasMaxLength(160);
                e.Property(x => x.Goal).HasMaxLength(2000);
                e.Property(x => x.Status).HasConversion<string>().IsRequired().HasMaxLength(32);
                e.Property(x => x.CreatedByUserId).IsRequired().HasMaxLength(450);
                e.Property(x => x.CreatedByRole).IsRequired().HasMaxLength(64);
                e.Property(x => x.UpdatedByUserId).HasMaxLength(450);
                e.Property(x => x.UpdatedByRole).HasMaxLength(64);
                e.Property(x => x.StartDate).HasColumnType("date");
                e.Property(x => x.EndDate).HasColumnType("date");
                e.Property(x => x.IsDeleted).HasDefaultValue(false);
            });

            builder.Entity<ActionSprintAuditLog>(e =>
            {
                e.HasIndex(x => new { x.SprintId, x.PerformedAt });
                e.HasIndex(x => x.PerformedByUserId);
                e.Property(x => x.ActionType).IsRequired().HasMaxLength(64);
                e.Property(x => x.PerformedByUserId).IsRequired().HasMaxLength(450);
                e.Property(x => x.PerformedByRole).IsRequired().HasMaxLength(64);
                e.Property(x => x.Remarks).HasMaxLength(2000);
                // SECTION: Keep sprint lifecycle audit entries with their sprint record
                e.HasOne(x => x.Sprint)
                    .WithMany(x => x.AuditLogs)
                    .HasForeignKey(x => x.SprintId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ActionTaskAuditLog>(e =>
            {
                e.HasIndex(x => new { x.TaskId, x.PerformedAt });
                e.HasIndex(x => x.PerformedByUserId);
                e.Property(x => x.ActionType).IsRequired().HasMaxLength(64);
                e.Property(x => x.PerformedByUserId).IsRequired().HasMaxLength(450);
                e.Property(x => x.PerformedByRole).IsRequired().HasMaxLength(64);
                e.Property(x => x.Remarks).HasMaxLength(2000);
                // SECTION: Enforce task-to-audit-log referential integrity
                e.HasOne(x => x.Task)
                    .WithMany()
                    .HasForeignKey(x => x.TaskId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ActionTaskUpdate>(e =>
            {
                // SECTION: Action task update indexing strategy
                e.HasIndex(x => new { x.TaskId, x.CreatedAtUtc });
                e.HasIndex(x => x.CreatedByUserId);
                e.HasIndex(x => x.IsDeleted);

                // SECTION: Action task update field constraints
                e.Property(x => x.CreatedByUserId).IsRequired().HasMaxLength(450);
                e.Property(x => x.CreatedByRole).HasMaxLength(64);
                e.Property(x => x.UpdateType).IsRequired().HasMaxLength(32);
                e.Property(x => x.Body).IsRequired().HasMaxLength(4000);
                e.Property(x => x.StatusSnapshot).HasMaxLength(32);
                e.Property(x => x.DueDateSnapshot).HasColumnType("date");
                e.Property(x => x.IsDeleted).HasDefaultValue(false);
                e.HasIndex(x => new { x.TaskId, x.IsDeleted, x.UpdateType, x.CreatedAtUtc })
                    .HasDatabaseName("IX_ActionTaskUpdates_TaskId_IsDeleted_UpdateType_CreatedAtUtc")
                    .IsDescending(false, false, false, true);

                // SECTION: Action task update relationship constraints
                e.HasOne<ActionTaskItem>()
                    .WithMany()
                    .HasForeignKey(x => x.TaskId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ActionTaskAttachment>(e =>
            {
                // SECTION: Action task attachment indexing strategy
                e.HasIndex(x => x.TaskId);
                e.HasIndex(x => x.UpdateId);
                e.HasIndex(x => x.IsDeleted);

                // SECTION: Action task attachment field constraints
                e.Property(x => x.UploadedByUserId).IsRequired().HasMaxLength(450);
                e.Property(x => x.OriginalFileName).IsRequired().HasMaxLength(260);
                e.Property(x => x.StorageKey).IsRequired().HasMaxLength(1024);
                e.Property(x => x.ContentType).IsRequired().HasMaxLength(200);
                e.Property(x => x.IsDeleted).HasDefaultValue(false);

                // SECTION: Action task attachment relationship constraints
                e.HasOne<ActionTaskItem>()
                    .WithMany()
                    .HasForeignKey(x => x.TaskId)
                    .OnDelete(DeleteBehavior.Cascade);

                // SECTION: Update link remains optional; attachment may exist without an update
                e.HasOne<ActionTaskUpdate>()
                    .WithMany()
                    .HasForeignKey(x => x.UpdateId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<Celebration>(e =>
            {
                e.HasIndex(x => x.DeletedUtc).HasFilter("\"DeletedUtc\" IS NULL");
                e.HasIndex(x => new { x.EventType, x.Month, x.Day });
                e.Property(x => x.EventType).ValueGeneratedNever();
                e.Property(x => x.Name).IsRequired().HasMaxLength(120);
                e.Property(x => x.SpouseName).HasMaxLength(120);
                e.Property(x => x.UserId).HasMaxLength(450);
                // One live birthday and one live anniversary per account, so the wish has one source.
                e.HasIndex(x => new { x.UserId, x.EventType })
                    .IsUnique()
                    .HasFilter("\"UserId\" IS NOT NULL AND \"DeletedUtc\" IS NULL");
            });

            builder.Entity<CollageSticker>(e =>
            {
                e.ToTable("CollageStickers");
                e.Property(x => x.Name).IsRequired().HasMaxLength(CollageSticker.NameMaxLength);
                e.Property(x => x.SearchWords).HasMaxLength(CollageSticker.SearchWordsMaxLength);
                e.Property(x => x.StorageKey).IsRequired().HasMaxLength(260);
                e.Property(x => x.CreatedByUserId).HasMaxLength(450);
                e.Property(x => x.Version).HasDefaultValue(1);
                e.HasIndex(x => new { x.IsRetired, x.SortOrder });
            });

            builder.Entity<AuthEvent>(e =>
            {
                e.HasIndex(x => new { x.Event, x.WhenUtc });
                e.Property(x => x.Event).HasMaxLength(32).IsRequired();
            });

            builder.Entity<DailyLoginStat>(e =>
            {
                e.HasIndex(x => x.Date).IsUnique();
            });

            builder.Entity<Event>(e =>
            {
                e.HasQueryFilter(x => !x.IsDeleted);
                e.Property(x => x.Category).HasConversion<byte>();
                // Two people saving the same event at the same moment: the second is refused, not
                // written over the first. Every write to an event sets UpdatedAt.
                e.Property(x => x.UpdatedAt).IsConcurrencyToken();
                e.HasIndex(x => x.StartUtc);
                e.HasIndex(x => x.EndUtc);
                e.Property(x => x.Title).IsRequired().HasMaxLength(160);
                e.Property(x => x.Location).HasMaxLength(160);
            });

            builder.Entity<StageTemplate>(e =>
            {
                e.HasIndex(x => new { x.Version, x.Code }).IsUnique();
                e.Property(x => x.Code).HasMaxLength(16);
                e.Property(x => x.Name).HasMaxLength(128);
            });

            builder.Entity<StageDependencyTemplate>(e =>
            {
                e.HasIndex(x => new { x.Version, x.FromStageCode, x.DependsOnStageCode }).IsUnique();
                e.Property(x => x.FromStageCode).HasMaxLength(16);
                e.Property(x => x.DependsOnStageCode).HasMaxLength(16);
            });

            builder.Entity<StageChecklistTemplate>(e =>
            {
                ConfigureRowVersion(e);
                e.HasIndex(x => new { x.Version, x.StageCode }).IsUnique();
                e.Property(x => x.Version).HasMaxLength(32);
                e.Property(x => x.StageCode).HasMaxLength(16).IsRequired();
                e.Property(x => x.Purpose).HasMaxLength(600);
                e.Property(x => x.PurposeUpdatedByUserId).HasMaxLength(450);
                e.Property(x => x.PurposeUpdatedOn).IsRequired(false);
                e.Property(x => x.UpdatedByUserId).HasMaxLength(450);
                e.Property(x => x.UpdatedOn).IsRequired(false);
                e.HasMany(x => x.Items)
                    .WithOne(x => x.Template)
                    .HasForeignKey(x => x.TemplateId)
                    .OnDelete(DeleteBehavior.Cascade);
                e.HasMany(x => x.AuditEntries)
                    .WithOne(x => x.Template)
                    .HasForeignKey(x => x.TemplateId)
                    .OnDelete(DeleteBehavior.Cascade);
                e.HasOne(x => x.PurposeUpdatedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.PurposeUpdatedByUserId)
                    .OnDelete(DeleteBehavior.SetNull);
                e.HasOne(x => x.UpdatedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.UpdatedByUserId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            builder.Entity<StageChecklistItemTemplate>(e =>
            {
                ConfigureRowVersion(e);
                e.HasIndex(x => new { x.TemplateId, x.Sequence }).IsUnique();
                e.Property(x => x.Text).HasMaxLength(512).IsRequired();
                e.Property(x => x.UpdatedByUserId).HasMaxLength(450);
                e.Property(x => x.UpdatedOn).IsRequired(false);
                e.HasOne(x => x.UpdatedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.UpdatedByUserId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            builder.Entity<StageChecklistAudit>(e =>
            {
                e.HasIndex(x => x.TemplateId);
                e.Property(x => x.Action).HasMaxLength(32).IsRequired();
                e.Property(x => x.PayloadJson).HasColumnType("jsonb");
                e.Property(x => x.PerformedByUserId).HasMaxLength(450);
                e.Property(x => x.PerformedOn).IsRequired();
                e.HasOne(x => x.Item)
                    .WithMany()
                    .HasForeignKey(x => x.ItemId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            builder.Entity<StageChangeRequest>(e =>
            {
                e.Property(x => x.StageCode).HasMaxLength(32).IsRequired();
                e.Property(x => x.RequestedStatus).HasMaxLength(16).IsRequired();
                e.Property(x => x.RequestedDate).HasColumnType("date");
                e.Property(x => x.RequestedStartDate).HasColumnType("date");
                e.Property(x => x.Note).HasMaxLength(1024);
                e.Property(x => x.RequestedByUserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.DecisionStatus).HasMaxLength(12).HasDefaultValue("Pending").IsRequired();
                e.Property(x => x.DecidedByUserId).HasMaxLength(450);
                e.Property(x => x.DecisionNote).HasMaxLength(1024);

                var pendingIndex = e.HasIndex(x => new { x.ProjectId, x.StageCode });
                pendingIndex.IsUnique();
                pendingIndex.HasDatabaseName("ux_stagechangerequests_pending");

                if (Database.IsSqlServer())
                {
                    pendingIndex.HasFilter("[DecisionStatus] = 'Pending'");
                    e.ToTable(tb =>
                        tb.HasCheckConstraint("CK_StageChangeRequests_DecisionStatus",
                            "[DecisionStatus] IN ('Pending','Approved','Rejected','Superseded')"));
                }
                else if (Database.IsNpgsql())
                {
                    pendingIndex.HasFilter("\"DecisionStatus\" = 'Pending'");
                    e.ToTable(tb =>
                        tb.HasCheckConstraint("CK_StageChangeRequests_DecisionStatus",
                            "\"DecisionStatus\" IN ('Pending','Approved','Rejected','Superseded')"));
                }
                else
                {
                    pendingIndex.HasFilter("DecisionStatus = 'Pending'");
                    e.ToTable(tb =>
                        tb.HasCheckConstraint("CK_StageChangeRequests_DecisionStatus",
                            "DecisionStatus IN ('Pending','Approved','Rejected','Superseded')"));
                }
            });

            builder.Entity<StageChangeLog>(e =>
            {
                e.Property(x => x.StageCode).HasMaxLength(32).IsRequired();
                e.Property(x => x.Action).HasMaxLength(16).IsRequired();
                e.Property(x => x.FromStatus).HasMaxLength(16);
                e.Property(x => x.ToStatus).HasMaxLength(16);
                e.Property(x => x.FromActualStart).HasColumnType("date");
                e.Property(x => x.ToActualStart).HasColumnType("date");
                e.Property(x => x.FromCompletedOn).HasColumnType("date");
                e.Property(x => x.ToCompletedOn).HasColumnType("date");
                e.Property(x => x.UserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.Note).HasMaxLength(1024);
                e.HasIndex(x => new { x.ProjectId, x.StageCode, x.At });

                const string allowedStageLogActions = "('Requested','Approved','Rejected','DirectApply','Applied','Superseded','AutoBackfill','Backfill','ActualsUpdated')";

                if (Database.IsSqlServer())
                {
                    e.ToTable(tb =>
                        tb.HasCheckConstraint("CK_StageChangeLogs_Action",
                            $"[Action] IN {allowedStageLogActions}"));
                }
                else if (Database.IsNpgsql())
                {
                    e.ToTable(tb =>
                        tb.HasCheckConstraint("CK_StageChangeLogs_Action",
                            $"\"Action\" IN {allowedStageLogActions}"));
                }
                else
                {
                    e.ToTable(tb =>
                        tb.HasCheckConstraint("CK_StageChangeLogs_Action",
                            $"Action IN {allowedStageLogActions}"));
                }
            });

            // Phase D Actual-correction proposals (D-2: schema only; services arrive in D-3).
            // Provider-conditional filters and checks follow the StageChangeRequest pattern.
            string Column(string name) => Database.IsSqlServer()
                ? $"[{name}]"
                : Database.IsNpgsql() ? $"\"{name}\"" : name;

            builder.Entity<ActualCorrectionRevision>(e =>
            {
                e.Property(x => x.Status).HasMaxLength(16).IsRequired();
                e.Property(x => x.EntryPoint).HasMaxLength(16).IsRequired();
                e.Property(x => x.SubmittedByUserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.Note).HasMaxLength(1024);
                e.Property(x => x.ContentHash).HasMaxLength(64).IsRequired();
                e.Property(x => x.ClosedByUserId).HasMaxLength(450);
                // Decision Centre remarks are up to 2000 characters; the full text lives here.
                e.Property(x => x.DecisionNote).HasMaxLength(2000);

                // Same delete behaviour as ProjectStages; purge also removes these explicitly.
                e.HasOne(x => x.Project)
                    .WithMany()
                    .HasForeignKey(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);

                // Lineage evidence. Restrict: a revision is only ever deleted with its project,
                // and purge clears both links first.
                e.HasOne<ActualCorrectionRevision>()
                    .WithMany()
                    .HasForeignKey(x => x.SupersedesRevisionId)
                    .HasConstraintName("FK_ActualCorrectionRevisions_SupersedesRevision")
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasOne<ActualCorrectionRevision>()
                    .WithMany()
                    .HasForeignKey(x => x.SupersededByRevisionId)
                    .HasConstraintName("FK_ActualCorrectionRevisions_SupersededByRevision")
                    .OnDelete(DeleteBehavior.Restrict);

                e.HasIndex(x => new { x.ProjectId, x.RevisionNo })
                    .IsUnique()
                    .HasDatabaseName("ux_actualcorrectionrevisions_project_revision");

                e.HasIndex(x => x.ProjectId)
                    .IsUnique()
                    .HasDatabaseName("ux_actualcorrectionrevisions_pending")
                    .HasFilter($"{Column("Status")} = 'Pending'");

                e.ToTable(tb =>
                {
                    tb.HasCheckConstraint("CK_ActualCorrectionRevisions_Status",
                        $"{Column("Status")} IN ('Pending','Superseded','Withdrawn','Approved','Rejected')");
                    tb.HasCheckConstraint("CK_ActualCorrectionRevisions_EntryPoint",
                        $"{Column("EntryPoint")} IN ('Editor','Backfill')");
                    tb.HasCheckConstraint("CK_ActualCorrectionRevisions_RevisionNo",
                        $"{Column("RevisionNo")} > 0");
                    // A pending revision has no closure; every terminal state records who closed it and when.
                    tb.HasCheckConstraint("CK_ActualCorrectionRevisions_Closure",
                        $"({Column("Status")} = 'Pending' AND {Column("ClosedOn")} IS NULL AND {Column("ClosedByUserId")} IS NULL) OR " +
                        $"({Column("Status")} <> 'Pending' AND {Column("ClosedOn")} IS NOT NULL AND {Column("ClosedByUserId")} IS NOT NULL)");
                });
            });

            builder.Entity<ActualCorrectionItem>(e =>
            {
                e.Property(x => x.StageCode).HasMaxLength(16).IsRequired();
                e.Property(x => x.Kind).HasMaxLength(16).IsRequired();
                // Same representation as ProjectStage.Status.
                e.Property(x => x.BeforeStatus).HasConversion<string>().HasMaxLength(32).IsRequired();
                e.Property(x => x.BeforeActualStart).HasColumnType("date");
                e.Property(x => x.BeforeCompletedOn).HasColumnType("date");
                e.Property(x => x.ProposedActualStart).HasColumnType("date");
                e.Property(x => x.ProposedCompletedOn).HasColumnType("date");
                e.Property(x => x.Note).HasMaxLength(1024);

                // Items are evidence: a revision cannot be deleted while it has items.
                e.HasOne(x => x.Revision)
                    .WithMany(x => x.Items)
                    .HasForeignKey(x => x.RevisionId)
                    .OnDelete(DeleteBehavior.Restrict);

                e.HasIndex(x => new { x.RevisionId, x.StageCode })
                    .IsUnique()
                    .HasDatabaseName("ux_actualcorrectionitems_revision_stage");

                e.ToTable(tb =>
                {
                    tb.HasCheckConstraint("CK_ActualCorrectionItems_Kind",
                        $"{Column("Kind")} IN ('Correction','Backfill')");
                    // An explicit clear never also proposes a start.
                    tb.HasCheckConstraint("CK_ActualCorrectionItems_ClearsActualStart",
                        $"NOT {Column("ClearsActualStart")} OR {Column("ProposedActualStart")} IS NULL");
                });
            });

            builder.Entity<PlanVersion>(e =>
            {
                e.HasIndex(x => new { x.ProjectId, x.VersionNo }).IsUnique();

                var draftIndex = e.HasIndex(x => new { x.ProjectId, x.OwnerUserId })
                    .IsUnique();

                if (Database.IsNpgsql())
                {
                    draftIndex.HasFilter("\"Status\" = 'Draft' AND \"OwnerUserId\" IS NOT NULL");
                }
                else if (Database.IsSqlServer())
                {
                    draftIndex.HasFilter("[Status] = 'Draft' AND [OwnerUserId] IS NOT NULL");
                }
                else
                {
                    draftIndex.HasFilter("Status = 'Draft' AND OwnerUserId IS NOT NULL");
                }
                e.Property(x => x.Title).HasMaxLength(64);
                e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
                e.Property(x => x.OwnerUserId).HasMaxLength(450);
                e.Property(x => x.CreatedByUserId).HasMaxLength(450);
                e.Property(x => x.SubmittedByUserId).HasMaxLength(450);
                e.Property(x => x.ApprovedByUserId).HasMaxLength(450);
                e.Property(x => x.RejectedByUserId).HasMaxLength(450);
                e.Property(x => x.RejectionNote).HasMaxLength(512);
                e.Property(x => x.AnchorStageCode).HasMaxLength(16);
                e.Property(x => x.TransitionRule).HasConversion<string>().HasMaxLength(32);
                e.Property(x => x.SkipWeekends).HasDefaultValue(true);
                e.Property(x => x.SkipHolidays).HasDefaultValue(true);
                e.Property(x => x.PncApplicable).HasDefaultValue(true);
                e.Property(x => x.PlanningInputVersion).HasDefaultValue(PlanningInputVersions.Legacy);
                e.HasOne(x => x.OwnerUser)
                    .WithMany()
                    .HasForeignKey(x => x.OwnerUserId)
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.SubmittedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.SubmittedByUserId)
                    .OnDelete(DeleteBehavior.SetNull);
                e.HasOne(x => x.ApprovedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.ApprovedByUserId)
                    .OnDelete(DeleteBehavior.SetNull);
                e.HasOne(x => x.RejectedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.RejectedByUserId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            builder.Entity<StagePlan>(e =>
            {
                e.HasIndex(x => new { x.PlanVersionId, x.StageCode }).IsUnique();
                e.Property(x => x.StageCode).HasMaxLength(16);
            });

        builder.Entity<ProjectStage>(e =>
        {
            e.HasIndex(x => new { x.ProjectId, x.StageCode }).IsUnique();
            e.Property(x => x.StageCode).HasMaxLength(16);
            e.Property(x => x.AutoCompletedFromCode).HasMaxLength(16);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.ActualStart).HasColumnType("date").IsRequired(false);
            e.Property(x => x.CompletedOn).HasColumnType("date").IsRequired(false);
            e.Property(x => x.RequiresBackfill).HasDefaultValue(false).IsRequired();
            e.Property(x => x.ForecastStart).HasColumnType("date");
            e.Property(x => x.ForecastDue).HasColumnType("date");
            e.ToTable("ProjectStages", tb =>
                tb.HasCheckConstraint(
                    "CK_ProjectStages_CompletedHasDate",
                    "\"Status\" <> 'Completed' OR \"CompletedOn\" IS NOT NULL OR \"RequiresBackfill\" IS TRUE"));
        });

            builder.Entity<StageShiftLog>(e =>
            {
                e.Property(x => x.StageCode).HasMaxLength(16);
                e.Property(x => x.CauseStageCode).HasMaxLength(16);
                e.Property(x => x.CauseType).HasMaxLength(24);
                e.HasIndex(x => new { x.ProjectId, x.StageCode, x.CreatedOn });
            });

            builder.Entity<ProjectScheduleSettings>(e =>
            {
                e.HasKey(x => x.ProjectId);
                e.Property(x => x.AnchorStart).HasColumnType("date");
                e.Property(x => x.NextStageStartPolicy).HasMaxLength(32).HasDefaultValue(NextStageStartPolicies.NextWorkingDay);
                e.HasOne(x => x.Project)
                    .WithOne()
                    .HasForeignKey<ProjectScheduleSettings>(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ProjectPlanDuration>(e =>
            {
                e.Property(x => x.StageCode).HasMaxLength(16);
                e.HasIndex(x => new { x.ProjectId, x.StageCode }).IsUnique();
                e.HasOne<Project>()
                    .WithMany()
                    .HasForeignKey(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<Holiday>(e =>
            {
                e.Property(x => x.Date).HasColumnType("date");
                e.Property(x => x.Name).HasMaxLength(160);
                e.Property(x => x.Type)
                    .HasConversion<int>()
                    .HasDefaultValue(HolidayType.Gazetted);
                e.Property(x => x.IsObservedAsOfficeHoliday).HasDefaultValue(true);
                e.Property(x => x.AuthorityReference).HasMaxLength(240);
                e.Property(x => x.ObservanceRemarks).HasMaxLength(1200);
                e.Property(x => x.ObservanceChangedByUserId).HasMaxLength(450);
                e.Property(x => x.ObservanceChangedUtc).HasColumnType("timestamp with time zone");
                e.HasIndex(x => x.Date);
                e.HasIndex(x => new { x.Date, x.Type });
                e.ToTable(table =>
                {
                    table.HasCheckConstraint(
                        "CK_Holidays_Type",
                        "\"Type\" IN (1, 2)");
                    table.HasCheckConstraint(
                        "CK_Holidays_GazettedObserved",
                        "\"Type\" <> 1 OR \"IsObservedAsOfficeHoliday\" = TRUE");
                });
                ConfigureRowVersion(e);
            });

            builder.Entity<UserActivityBucket>(e =>
            {
                e.Property(x => x.UserId).HasMaxLength(450);
                e.Property(x => x.ModuleKey).HasMaxLength(64);
                e.Property(x => x.BucketStartUtc).HasColumnType("timestamp with time zone");
                e.Property(x => x.FirstSeenUtc).HasColumnType("timestamp with time zone");
                e.Property(x => x.LastSeenUtc).HasColumnType("timestamp with time zone");
                e.Property(x => x.ActivityDateIst).HasColumnType("date");
                e.HasIndex(x => new { x.UserId, x.BucketStartUtc, x.ModuleKey }).IsUnique();
                e.HasIndex(x => new { x.ActivityDateIst, x.UserId });
                e.HasIndex(x => new { x.ModuleKey, x.ActivityDateIst });
                e.HasOne(x => x.User)
                    .WithMany()
                    .HasForeignKey(x => x.UserId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<UserActivityDailySummary>(e =>
            {
                e.Property(x => x.UserId).HasMaxLength(450);
                e.Property(x => x.ActivityDateIst).HasColumnType("date");
                e.Property(x => x.FirstSeenUtc).HasColumnType("timestamp with time zone");
                e.Property(x => x.LastSeenUtc).HasColumnType("timestamp with time zone");
                e.HasIndex(x => new { x.UserId, x.ActivityDateIst }).IsUnique();
                e.HasIndex(x => x.ActivityDateIst);
                e.HasOne(x => x.User)
                    .WithMany()
                    .HasForeignKey(x => x.UserId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<PlanApprovalLog>(e =>
            {
                e.HasIndex(x => x.PlanVersionId);
                e.HasIndex(x => x.PerformedByUserId);
                e.Property(x => x.Action).HasMaxLength(64);
                e.Property(x => x.Note).HasMaxLength(1024);
                e.Property(x => x.PerformedByUserId).HasMaxLength(450);
                e.HasOne(x => x.PlanVersion)
                    .WithMany(p => p.ApprovalLogs)
                    .HasForeignKey(x => x.PlanVersionId)
                    .OnDelete(DeleteBehavior.Cascade);
                e.HasOne(x => x.PerformedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.PerformedByUserId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<ProjectComment>(e =>
            {
                e.HasIndex(x => new { x.ProjectId, x.CreatedOn });
                e.Property(x => x.Body).IsRequired().HasMaxLength(2000);
                e.Property(x => x.Type).HasConversion<string>().HasMaxLength(32);
                e.Property(x => x.CreatedByUserId).HasMaxLength(450);
                e.Property(x => x.EditedByUserId).HasMaxLength(450);
                e.Property(x => x.CreatedOn).HasDefaultValueSql("CURRENT_TIMESTAMP");
                e.Property(x => x.Pinned).HasDefaultValue(false);
                e.Property(x => x.IsDeleted).HasDefaultValue(false);
                e.HasOne(x => x.Project)
                    .WithMany()
                    .HasForeignKey(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
                e.HasOne(x => x.ProjectStage)
                    .WithMany()
                    .HasForeignKey(x => x.ProjectStageId)
                    .OnDelete(DeleteBehavior.Cascade);
                e.HasOne(x => x.ParentComment)
                    .WithMany(x => x.Replies)
                    .HasForeignKey(x => x.ParentCommentId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ProjectCommentAttachment>(e =>
            {
                e.HasIndex(x => x.CommentId);
                e.Property(x => x.StoredFileName).HasMaxLength(260);
                e.Property(x => x.OriginalFileName).HasMaxLength(260);
                e.Property(x => x.ContentType).HasMaxLength(128);
                e.Property(x => x.StoragePath).HasMaxLength(512);
                e.Property(x => x.UploadedByUserId).HasMaxLength(450);
                e.HasOne(x => x.Comment)
                    .WithMany(c => c.Attachments)
                    .HasForeignKey(x => x.CommentId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ProjectCommentMention>(e =>
            {
                e.HasIndex(x => new { x.CommentId, x.UserId }).IsUnique();
                e.Property(x => x.UserId).HasMaxLength(450);
                e.HasOne(x => x.Comment)
                    .WithMany(c => c.Mentions)
                    .HasForeignKey(x => x.CommentId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<Remark>(e =>
            {
                ConfigureRowVersion(e);
                e.Property(x => x.AuthorUserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.AuthorRole).HasConversion<string>().HasMaxLength(64).IsRequired();
                e.Property(x => x.Type).HasConversion<string>().HasMaxLength(32).IsRequired();
                e.Property(x => x.Scope)
                    .HasConversion<string>()
                    .HasMaxLength(32)
                    .HasDefaultValue(RemarkScope.General)
                    .IsRequired();
                e.Property(x => x.Body).HasMaxLength(4000).IsRequired();
                e.Property(x => x.StageRef).HasMaxLength(64);
                e.Property(x => x.StageNameSnapshot).HasMaxLength(256);
                e.Property(x => x.DeletedByUserId).HasMaxLength(450);
                e.Property(x => x.DeletedByRole).HasConversion<string>().HasMaxLength(64);
                e.Property(x => x.EventDate).HasColumnType("date").IsRequired();
                e.Property(x => x.CreatedAtUtc).IsRequired();
                e.Property(x => x.LastEditedAtUtc);
                e.Property(x => x.DeletedAtUtc);
                e.HasIndex(x => new { x.ProjectId, x.IsDeleted, x.CreatedAtUtc })
                    .HasDatabaseName("IX_Remarks_ProjectId_IsDeleted_CreatedAtUtc")
                    .IsDescending(false, false, true);
                e.HasIndex(x => new { x.ProjectId, x.IsDeleted, x.Type, x.EventDate })
                    .HasDatabaseName("IX_Remarks_ProjectId_IsDeleted_Type_EventDate");
                e.HasIndex(x => new { x.ProjectId, x.IsDeleted, x.Type, x.CreatedAtUtc })
                    .HasDatabaseName("IX_Remarks_ProjectId_Deleted_Type_CreatedAt")
                    .IsDescending(false, false, false, true);
                e.HasIndex(x => new { x.ProjectId, x.IsDeleted, x.Scope, x.CreatedAtUtc })
                    .HasDatabaseName("IX_Remarks_ProjectId_IsDeleted_Scope_CreatedAtUtc")
                    .IsDescending(false, false, false, true);
                e.HasOne(x => x.Project)
                    .WithMany(x => x.Remarks)
                    .HasForeignKey(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<RemarkMention>(e =>
            {
                e.HasIndex(x => new { x.RemarkId, x.UserId }).IsUnique();
                e.Property(x => x.UserId).HasMaxLength(450);
                e.HasOne(x => x.Remark)
                    .WithMany(r => r.Mentions)
                    .HasForeignKey(x => x.RemarkId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<RemarkAudit>(e =>
            {
                e.HasIndex(x => x.RemarkId);
                e.Property(x => x.Action).HasConversion<string>().HasMaxLength(32).IsRequired();
                e.Property(x => x.SnapshotType).HasConversion<string>().HasMaxLength(32).IsRequired();
                e.Property(x => x.SnapshotScope)
                    .HasConversion<string>()
                    .HasMaxLength(32)
                    .HasDefaultValue(RemarkScope.General)
                    .IsRequired();
                e.Property(x => x.SnapshotAuthorRole).HasConversion<string>().HasMaxLength(64).IsRequired();
                e.Property(x => x.SnapshotDeletedByRole).HasConversion<string>().HasMaxLength(64);
                e.Property(x => x.ActorRole).HasConversion<string>().HasMaxLength(64).IsRequired();
                e.Property(x => x.ActorUserId).HasMaxLength(450);
                e.Property(x => x.SnapshotAuthorUserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.SnapshotDeletedByUserId).HasMaxLength(450);
                e.Property(x => x.SnapshotStageRef).HasMaxLength(64);
                e.Property(x => x.SnapshotStageName).HasMaxLength(256);
                e.Property(x => x.SnapshotBody).HasMaxLength(4000).IsRequired();
                e.Property(x => x.Meta).HasColumnType("jsonb").IsRequired(false);
                e.Property(x => x.SnapshotEventDate).HasColumnType("date");
                e.HasOne(x => x.Remark)
                    .WithMany(x => x.AuditEntries)
                    .HasForeignKey(x => x.RemarkId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<TrainingType>(entity =>
            {
                ConfigureRowVersion(entity);
                entity.ToTable("TrainingTypes");
                entity.Property(x => x.Name).HasMaxLength(128).IsRequired();
                entity.Property(x => x.Description).HasMaxLength(512);
                entity.Property(x => x.DisplayOrder).HasDefaultValue(0);
                entity.Property(x => x.IsActive).HasDefaultValue(true);
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450).IsRequired();
                entity.Property(x => x.LastModifiedByUserId).HasMaxLength(450);
                entity.Property(x => x.CreatedAtUtc).HasDefaultValueSql("now() at time zone 'utc'");
                if (Database.IsNpgsql())
                {
                    entity.Property(x => x.CreatedAtUtc).HasColumnType("timestamp with time zone");
                    entity.Property(x => x.LastModifiedAtUtc).HasColumnType("timestamp with time zone");
                }
                else if (Database.IsSqlServer())
                {
                    entity.Property(x => x.CreatedAtUtc).HasDefaultValueSql("GETUTCDATE()");
                }
                else
                {
                    entity.Property(x => x.CreatedAtUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                }

                entity.HasIndex(x => x.Name).IsUnique();

                var trainingTypeSeedCreatedAt = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
                entity.HasData(
                    new TrainingType
                    {
                        Id = new Guid("f4a9b1c7-0a3c-46da-92ff-39b861fd4c91"),
                        Name = "Simulator",
                        Description = "Simulator-based training sessions.",
                        DisplayOrder = 1,
                        IsActive = true,
                        CreatedAtUtc = trainingTypeSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("4d9b6f75-8d96-47d4-9d41-9f4f4a0ea679").ToByteArray()
                    },
                    new TrainingType
                    {
                        Id = new Guid("39f0d83c-5322-4a6d-bd1c-1b4dfbb5887b"),
                        Name = "Drone",
                        Description = "Drone operator and maintenance training.",
                        DisplayOrder = 2,
                        IsActive = true,
                        CreatedAtUtc = trainingTypeSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("d2f391bc-64a4-4c36-9218-1a3ba9bdeaf9").ToByteArray()
                    });
            });

            builder.Entity<TrainingRankCategoryMap>(entity =>
            {
                ConfigureRowVersion(entity);
                entity.ToTable("TrainingRankCategoryMap");
                entity.Property(x => x.Rank).HasMaxLength(64).IsRequired();
                entity.Property(x => x.IsActive).HasDefaultValue(true);
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450).IsRequired();
                entity.Property(x => x.LastModifiedByUserId).HasMaxLength(450);
                entity.Property(x => x.CreatedAtUtc).HasDefaultValueSql("now() at time zone 'utc'");
                if (Database.IsNpgsql())
                {
                    entity.Property(x => x.CreatedAtUtc).HasColumnType("timestamp with time zone");
                    entity.Property(x => x.LastModifiedAtUtc).HasColumnType("timestamp with time zone");
                }
                else if (Database.IsSqlServer())
                {
                    entity.Property(x => x.CreatedAtUtc).HasDefaultValueSql("GETUTCDATE()");
                }
                else
                {
                    entity.Property(x => x.CreatedAtUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                }

                entity.HasIndex(x => x.Rank).IsUnique();

                var rankSeedCreatedAt = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
                entity.HasData(
                    new TrainingRankCategoryMap
                    {
                        Id = 1,
                        Rank = "Lt",
                        Category = TrainingCategory.Officer,
                        IsActive = true,
                        CreatedAtUtc = rankSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("5f6f9f3d-22ff-4a8f-9ef2-7cb3f1a90513").ToByteArray()
                    },
                    new TrainingRankCategoryMap
                    {
                        Id = 2,
                        Rank = "Capt",
                        Category = TrainingCategory.Officer,
                        IsActive = true,
                        CreatedAtUtc = rankSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("d6cda0a6-6a56-4b34-9dbe-a690b58cdbdf").ToByteArray()
                    },
                    new TrainingRankCategoryMap
                    {
                        Id = 3,
                        Rank = "Maj",
                        Category = TrainingCategory.Officer,
                        IsActive = true,
                        CreatedAtUtc = rankSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("56658d8a-1d3b-4d9a-bf35-f8f0a7f1da6b").ToByteArray()
                    },
                    new TrainingRankCategoryMap
                    {
                        Id = 4,
                        Rank = "Lt Col",
                        Category = TrainingCategory.Officer,
                        IsActive = true,
                        CreatedAtUtc = rankSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("a79b2734-37ce-4aa0-8fa7-1e43d5c6a6f4").ToByteArray()
                    },
                    new TrainingRankCategoryMap
                    {
                        Id = 5,
                        Rank = "Col",
                        Category = TrainingCategory.Officer,
                        IsActive = true,
                        CreatedAtUtc = rankSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("1efc757a-04fc-4e22-86e5-2cc9be3a81d7").ToByteArray()
                    },
                    new TrainingRankCategoryMap
                    {
                        Id = 6,
                        Rank = "Brig",
                        Category = TrainingCategory.Officer,
                        IsActive = true,
                        CreatedAtUtc = rankSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("a8f6a9c7-5fd1-4c53-8e2a-c2b9f1b0f0d7").ToByteArray()
                    },
                    new TrainingRankCategoryMap
                    {
                        Id = 7,
                        Rank = "Maj Gen",
                        Category = TrainingCategory.Officer,
                        IsActive = true,
                        CreatedAtUtc = rankSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("2d9f1234-338e-4d4a-bf67-3ac13096a4b8").ToByteArray()
                    },
                    new TrainingRankCategoryMap
                    {
                        Id = 8,
                        Rank = "Lt Gen",
                        Category = TrainingCategory.Officer,
                        IsActive = true,
                        CreatedAtUtc = rankSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("4f8b291c-2f26-4b69-9b6f-433b2116b1d9").ToByteArray()
                    },
                    new TrainingRankCategoryMap
                    {
                        Id = 9,
                        Rank = "Gen",
                        Category = TrainingCategory.Officer,
                        IsActive = true,
                        CreatedAtUtc = rankSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("c9c021ba-91ae-42c1-b9e8-930e10b7c47e").ToByteArray()
                    },
                    new TrainingRankCategoryMap
                    {
                        Id = 10,
                        Rank = "Naib Subedar",
                        Category = TrainingCategory.JuniorCommissionedOfficer,
                        IsActive = true,
                        CreatedAtUtc = rankSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("f5d7a678-d2ec-4d4b-a4e5-2c4d56f3f1b4").ToByteArray()
                    },
                    new TrainingRankCategoryMap
                    {
                        Id = 11,
                        Rank = "Subedar",
                        Category = TrainingCategory.JuniorCommissionedOfficer,
                        IsActive = true,
                        CreatedAtUtc = rankSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("a61689b0-44a8-4740-9451-a2a9639f4d9d").ToByteArray()
                    },
                    new TrainingRankCategoryMap
                    {
                        Id = 12,
                        Rank = "Subedar Major",
                        Category = TrainingCategory.JuniorCommissionedOfficer,
                        IsActive = true,
                        CreatedAtUtc = rankSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("e3c2b5d9-12af-47ac-b69f-68e8e6f5d3c1").ToByteArray()
                    },
                    new TrainingRankCategoryMap
                    {
                        Id = 13,
                        Rank = "Sepoy",
                        Category = TrainingCategory.OtherRank,
                        IsActive = true,
                        CreatedAtUtc = rankSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("0a7d2f5e-bbb4-4bd8-b73d-94a5082a4d0c").ToByteArray()
                    },
                    new TrainingRankCategoryMap
                    {
                        Id = 14,
                        Rank = "Lance Naik",
                        Category = TrainingCategory.OtherRank,
                        IsActive = true,
                        CreatedAtUtc = rankSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("9a9f4c8e-0a12-4e5f-901b-9714fcb7d9c2").ToByteArray()
                    },
                    new TrainingRankCategoryMap
                    {
                        Id = 15,
                        Rank = "Naik",
                        Category = TrainingCategory.OtherRank,
                        IsActive = true,
                        CreatedAtUtc = rankSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("b2e5f7c3-7d15-4ee2-9bf1-0c684b27dce9").ToByteArray()
                    },
                    new TrainingRankCategoryMap
                    {
                        Id = 16,
                        Rank = "Havildar",
                        Category = TrainingCategory.OtherRank,
                        IsActive = true,
                        CreatedAtUtc = rankSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("8d96f2bc-12d4-43f4-8d6b-2bb07948f3d9").ToByteArray()
                    });
            });

            builder.Entity<Training>(entity =>
            {
                ConfigureRowVersion(entity);
                entity.ToTable("Trainings");
                entity.Property(x => x.Notes).HasMaxLength(2000);
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450).IsRequired();
                entity.Property(x => x.LastModifiedByUserId).HasMaxLength(450);
                entity.Property(x => x.CreatedAtUtc).HasDefaultValueSql("now() at time zone 'utc'");
                if (Database.IsNpgsql())
                {
                    entity.Property(x => x.CreatedAtUtc).HasColumnType("timestamp with time zone");
                    entity.Property(x => x.LastModifiedAtUtc).HasColumnType("timestamp with time zone");
                    entity.Property(x => x.StartDate).HasColumnType("date");
                    entity.Property(x => x.EndDate).HasColumnType("date");
                }
                else if (Database.IsSqlServer())
                {
                    entity.Property(x => x.CreatedAtUtc).HasDefaultValueSql("GETUTCDATE()");
                    entity.Property(x => x.StartDate).HasColumnType("date");
                    entity.Property(x => x.EndDate).HasColumnType("date");
                }
                else
                {
                    entity.Property(x => x.CreatedAtUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                }

                entity.HasIndex(x => x.TrainingTypeId).HasDatabaseName("IX_Trainings_TrainingTypeId");
                entity.HasIndex(x => x.StartDate).HasDatabaseName("IX_Trainings_StartDate");
                entity.HasIndex(x => x.EndDate).HasDatabaseName("IX_Trainings_EndDate");
                entity.HasIndex(x => x.TrainingYear).HasDatabaseName("IX_Trainings_TrainingYear");

                entity.HasOne(x => x.TrainingType)
                    .WithMany(x => x.Trainings)
                    .HasForeignKey(x => x.TrainingTypeId)
                    .OnDelete(DeleteBehavior.Restrict);

                entity.HasOne(x => x.Counters)
                    .WithOne(x => x.Training)
                    .HasForeignKey<TrainingCounters>(x => x.TrainingId)
                    .OnDelete(DeleteBehavior.Cascade);

                entity.HasMany(x => x.ProjectLinks)
                    .WithOne(x => x.Training)
                    .HasForeignKey(x => x.TrainingId)
                    .OnDelete(DeleteBehavior.Cascade);

                entity.HasMany(x => x.DeleteRequests)
                    .WithOne(x => x.Training)
                    .HasForeignKey(x => x.TrainingId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<TrainingCounters>(entity =>
            {
                ConfigureRowVersion(entity);
                entity.ToTable("TrainingCounters");
                entity.HasKey(x => x.TrainingId);

                // SECTION: Training counters updated-at default aligned with model snapshot
                var updatedAt = entity.Property(x => x.UpdatedAtUtc)
                    .ValueGeneratedOnAdd();

                if (Database.IsNpgsql())
                {
                    updatedAt.HasColumnType("timestamp with time zone");
                    updatedAt.HasDefaultValueSql("timezone('utc', now())");
                }
                else if (Database.IsSqlServer())
                {
                    updatedAt.HasDefaultValueSql("GETUTCDATE()");
                }
                else
                {
                    updatedAt.HasDefaultValueSql("CURRENT_TIMESTAMP");
                }

                entity.Property(x => x.Source)
                    .HasConversion<string>()
                    .HasMaxLength(32)
                    .IsRequired();
            });

            builder.Entity<TrainingProject>(entity =>
            {
                ConfigureRowVersion(entity);
                entity.ToTable("TrainingProjects");
                entity.HasKey(x => new { x.TrainingId, x.ProjectId });
                entity.Property(x => x.AllocationShare).HasColumnType("numeric(9,4)").HasDefaultValue(0);
                entity.HasIndex(x => x.ProjectId).HasDatabaseName("IX_TrainingProjects_ProjectId");
                entity.HasOne(x => x.Project)
                    .WithMany()
                    .HasForeignKey(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<TrainingTrainee>(entity =>
            {
                ConfigureRowVersion(entity);
                entity.ToTable("TrainingTrainees");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.ArmyNumber).HasMaxLength(32);
                entity.Property(x => x.Rank).HasMaxLength(128).IsRequired();
                entity.Property(x => x.Name).HasMaxLength(256).IsRequired();
                entity.Property(x => x.UnitName).HasMaxLength(256).IsRequired();
                entity.Property(x => x.Category).IsRequired();

                entity.HasIndex(x => x.TrainingId);

                var uniqueArmyNumberIndex = entity.HasIndex(x => new { x.TrainingId, x.ArmyNumber })
                    .IsUnique();

                if (Database.IsNpgsql())
                {
                    uniqueArmyNumberIndex.HasFilter("\"ArmyNumber\" IS NOT NULL");
                }
                else if (Database.IsSqlServer())
                {
                    uniqueArmyNumberIndex.HasFilter("[ArmyNumber] IS NOT NULL");
                }
                else
                {
                    uniqueArmyNumberIndex.HasFilter("ArmyNumber IS NOT NULL");
                }

                entity.HasOne(x => x.Training)
                    .WithMany(x => x.Trainees)
                    .HasForeignKey(x => x.TrainingId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ActivityType>(entity =>
            {
                ConfigureRowVersion(entity);
                entity.ToTable("ActivityTypes");
                entity.Property(x => x.Name).HasMaxLength(120).IsRequired();
                entity.Property(x => x.Description).HasMaxLength(512);
                entity.Property(x => x.IsActive).HasDefaultValue(true);
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450).IsRequired();
                entity.Property(x => x.LastModifiedByUserId).HasMaxLength(450);
                entity.Property(x => x.CreatedAtUtc).HasDefaultValueSql("now() at time zone 'utc'");
                if (Database.IsNpgsql())
                {
                    entity.Property(x => x.CreatedAtUtc).HasColumnType("timestamp with time zone");
                    entity.Property(x => x.LastModifiedAtUtc).HasColumnType("timestamp with time zone");
                }
                else if (Database.IsSqlServer())
                {
                    entity.Property(x => x.CreatedAtUtc).HasDefaultValueSql("GETUTCDATE()");
                }
                else
                {
                    entity.Property(x => x.CreatedAtUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                }

                entity.HasIndex(x => x.Name)
                    .HasDatabaseName("UX_ActivityTypes_Name")
                    .IsUnique();

                entity.HasOne(x => x.CreatedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.CreatedByUserId)
                    .OnDelete(DeleteBehavior.Restrict);

                entity.HasOne(x => x.LastModifiedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.LastModifiedByUserId)
                    .OnDelete(DeleteBehavior.SetNull);

                var activityTypeSeedCreatedAt = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
                entity.HasData(
                    new ActivityType
                    {
                        Id = 1,
                        Name = "Adm Activities",
                        Description = "All types of administrative tasks/ events or activities.",
                        IsActive = true,
                        CreatedAtUtc = activityTypeSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("a9c3d0d8-0ff9-49c0-8b76-5fc11d5c10de").ToByteArray()
                    },
                    new ActivityType
                    {
                        Id = 2,
                        Name = "Inspections",
                        Description = "All internal and external inspections.",
                        IsActive = true,
                        CreatedAtUtc = activityTypeSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("1bcf5f8d-94b6-4fbb-89df-d1df0f9e9c42").ToByteArray()
                    },
                    new ActivityType
                    {
                        Id = 3,
                        Name = "Academia Interaction",
                        Description = "Engagements with academic institutions and partners.",
                        IsActive = true,
                        CreatedAtUtc = activityTypeSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("dc9b1c7a-4f83-4d17-8e37-9fd2665a1e3b").ToByteArray()
                    },
                    new ActivityType
                    {
                        Id = 4,
                        Name = "Industry Interaction",
                        Description = "Collaboration with industry stakeholders and forums.",
                        IsActive = true,
                        CreatedAtUtc = activityTypeSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("70be99f8-1137-4e7f-9e63-2f086b5c684d").ToByteArray()
                    },
                    new ActivityType
                    {
                        Id = 5,
                        Name = "Seminar/ Lecture",
                        Description = "Educational seminars, lectures, and talks.",
                        IsActive = true,
                        CreatedAtUtc = activityTypeSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("c775fa92-432d-49b9-8f62-6f8eea0c7e9b").ToByteArray()
                    },
                    new ActivityType
                    {
                        Id = 6,
                        Name = "Misc",
                        Description = "Activities that do not fit other defined categories.",
                        IsActive = true,
                        CreatedAtUtc = activityTypeSeedCreatedAt,
                        CreatedByUserId = "system",
                        RowVersion = new Guid("5c020d8c-7a4b-4f4f-8822-9f6cf208887f").ToByteArray()
                    });
            });

            builder.Entity<Activity>(entity =>
            {
                ConfigureRowVersion(entity);
                entity.ToTable("Activities");
                entity.Property(x => x.Title).HasMaxLength(200).IsRequired();
                entity.Property(x => x.Description).HasMaxLength(2000);
                entity.Property(x => x.Location).HasMaxLength(450);
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450).IsRequired();
                entity.Property(x => x.LastModifiedByUserId).HasMaxLength(450);
                entity.Property(x => x.DeletedByUserId).HasMaxLength(450);
                entity.Property(x => x.IsDeleted).HasDefaultValue(false);
                entity.Property(x => x.CreatedAtUtc).HasDefaultValueSql("now() at time zone 'utc'");
                if (Database.IsNpgsql())
                {
                    entity.Property(x => x.CreatedAtUtc).HasColumnType("timestamp with time zone");
                    entity.Property(x => x.LastModifiedAtUtc).HasColumnType("timestamp with time zone");
                    entity.Property(x => x.DeletedAtUtc).HasColumnType("timestamp with time zone");
                    entity.Property(x => x.ScheduledStartUtc).HasColumnType("timestamp with time zone");
                    entity.Property(x => x.ScheduledEndUtc).HasColumnType("timestamp with time zone");
                }
                else if (Database.IsSqlServer())
                {
                    entity.Property(x => x.CreatedAtUtc).HasDefaultValueSql("GETUTCDATE()");
                }
                else
                {
                    entity.Property(x => x.CreatedAtUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                }

                entity.HasIndex(x => x.ActivityTypeId)
                    .HasDatabaseName("IX_Activities_ActivityTypeId");

                entity.HasIndex(x => x.CreatedAtUtc)
                    .HasDatabaseName("IX_Activities_CreatedAtUtc");

                entity.HasIndex(x => x.ScheduledStartUtc)
                    .HasDatabaseName("IX_Activities_ScheduledStartUtc");

                entity.HasOne(x => x.ActivityType)
                    .WithMany(x => x.Activities)
                    .HasForeignKey(x => x.ActivityTypeId)
                    .OnDelete(DeleteBehavior.Restrict);

                entity.HasOne(x => x.CreatedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.CreatedByUserId)
                    .OnDelete(DeleteBehavior.Restrict);

                entity.HasOne(x => x.LastModifiedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.LastModifiedByUserId)
                    .OnDelete(DeleteBehavior.SetNull);

                entity.HasOne(x => x.DeletedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.DeletedByUserId)
                    .OnDelete(DeleteBehavior.SetNull);

                entity.HasMany(x => x.Attachments)
                    .WithOne(x => x.Activity)
                    .HasForeignKey(x => x.ActivityId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ActivityAttachment>(entity =>
            {
                ConfigureRowVersion(entity);
                entity.ToTable("ActivityAttachments");
                entity.Property(x => x.StorageKey).HasMaxLength(260).IsRequired();
                entity.Property(x => x.OriginalFileName).HasMaxLength(260).IsRequired();
                entity.Property(x => x.ContentType).HasMaxLength(128).IsRequired();
                entity.Property(x => x.UploadedByUserId).HasMaxLength(450).IsRequired();
                entity.Property(x => x.FileSize).HasConversion<long>();
                entity.Property(x => x.UploadedAtUtc).HasDefaultValueSql("now() at time zone 'utc'");

                if (Database.IsNpgsql())
                {
                    entity.Property(x => x.UploadedAtUtc).HasColumnType("timestamp with time zone");
                }
                else if (Database.IsSqlServer())
                {
                    entity.Property(x => x.UploadedAtUtc).HasDefaultValueSql("GETUTCDATE()");
                }
                else
                {
                    entity.Property(x => x.UploadedAtUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                }

                entity.HasIndex(x => x.ActivityId)
                    .HasDatabaseName("IX_ActivityAttachments_ActivityId");

                entity.HasIndex(x => x.UploadedAtUtc)
                    .HasDatabaseName("IX_ActivityAttachments_UploadedAtUtc");

                entity.HasOne(x => x.UploadedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.UploadedByUserId)
                    .OnDelete(DeleteBehavior.Restrict);
            });


            // SECTION: Transactional media-ingestion outbox
            builder.Entity<PrismMediaOutboxMessage>(entity =>
            {
                entity.ToTable("PrismMediaOutboxMessages");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.EventId).IsRequired();
                entity.Property(x => x.EventType).HasConversion<string>().HasMaxLength(64).IsRequired();
                entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
                entity.Property(x => x.StorageKey).HasMaxLength(260);
                entity.Property(x => x.Reason).HasMaxLength(512);
                entity.Property(x => x.LockedBy).HasMaxLength(128);
                entity.Property(x => x.LastError).HasMaxLength(2048);
                entity.Property(x => x.MaxAttempts).HasDefaultValue(10);
                entity.HasIndex(x => x.EventId).IsUnique();
                entity.HasIndex(x => new { x.Status, x.AvailableAfterUtc, x.Id })
                    .HasDatabaseName("IX_PrismMediaOutboxMessages_Queue");
                entity.HasIndex(x => new { x.ActivityId, x.Status });
                entity.HasIndex(x => new { x.AttachmentId, x.Status });
                entity.HasIndex(x => x.LockExpiresAtUtc);
            });


            // SECTION: Industry partners model configuration
            builder.Entity<IndustryPartner>(entity =>
            {
                entity.ToTable("IndustryPartners");
                ConfigureRowVersion(entity);
                entity.Property(x => x.Name).HasMaxLength(200).IsRequired();
                entity.Property(x => x.NormalizedName).HasMaxLength(200).IsRequired();
                entity.Property(x => x.Location).HasMaxLength(2000);
                entity.Property(x => x.NormalizedLocation).HasMaxLength(2000);
                entity.Property(x => x.Remarks).HasMaxLength(4000);
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450).IsRequired();
                entity.Property(x => x.UpdatedByUserId).HasMaxLength(450);

                var nullLocationUnique = entity.HasIndex(x => x.NormalizedName)
                    .HasDatabaseName("UX_IndustryPartners_NormalizedName_LocationNull")
                    .IsUnique();
                nullLocationUnique.HasFilter("\"NormalizedLocation\" IS NULL");

                var withLocationUnique = entity.HasIndex(x => new { x.NormalizedName, x.NormalizedLocation })
                    .HasDatabaseName("UX_IndustryPartners_NormalizedName_NormalizedLocation")
                    .IsUnique();
                withLocationUnique.HasFilter("\"NormalizedLocation\" IS NOT NULL");

                entity.HasOne<IndustryPartnerContact>()
                    .WithMany()
                    .HasForeignKey(x => x.PrimaryContactId)
                    .OnDelete(DeleteBehavior.SetNull);
            });

            builder.Entity<IndustryPartnerContact>(entity =>
            {
                entity.ToTable("IndustryPartnerContacts", table =>
                {
                    table.HasCheckConstraint(
                        "CK_IndustryPartnerContacts_PhoneOrEmail",
                        "(nullif(trim(coalesce(\"Phone\", '')), '') is not null) OR (nullif(trim(coalesce(\"Email\", '')), '') is not null)");
                });
                ConfigureRowVersion(entity);
                entity.Property(x => x.Name).HasMaxLength(200);
                entity.Property(x => x.Phone).HasMaxLength(64);
                entity.Property(x => x.Email).HasMaxLength(256);
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450);
                entity.HasOne(x => x.IndustryPartner)
                    .WithMany(x => x.Contacts)
                    .HasForeignKey(x => x.IndustryPartnerId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<IndustryPartnerAttachment>(entity =>
            {
                entity.ToTable("IndustryPartnerAttachments");
                ConfigureRowVersion(entity);
                entity.Property(x => x.OriginalFileName).HasMaxLength(260).IsRequired();
                entity.Property(x => x.StorageKey).HasMaxLength(260).IsRequired();
                entity.Property(x => x.ContentType).HasMaxLength(128).IsRequired();
                entity.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
                entity.Property(x => x.UploadedByUserId).HasMaxLength(450).IsRequired();
                entity.HasOne(x => x.IndustryPartner)
                    .WithMany(x => x.Attachments)
                    .HasForeignKey(x => x.IndustryPartnerId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<IndustryPartnerProject>(entity =>
            {
                entity.ToTable("IndustryPartnerProjects");
                ConfigureRowVersion(entity);
                entity.HasKey(x => new { x.IndustryPartnerId, x.ProjectId });
                entity.Property(x => x.LinkedByUserId).HasMaxLength(450).IsRequired();
                entity.HasOne(x => x.IndustryPartner)
                    .WithMany(x => x.PartnerProjects)
                    .HasForeignKey(x => x.IndustryPartnerId)
                    .OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(x => x.Project)
                    .WithMany()
                    .HasForeignKey(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ActivityDeleteRequest>(entity =>
            {
                ConfigureRowVersion(entity);
                entity.ToTable("ActivityDeleteRequests");
                entity.Property(x => x.RequestedByUserId).HasMaxLength(450).IsRequired();
                entity.Property(x => x.ApprovedByUserId).HasMaxLength(450);
                entity.Property(x => x.RejectedByUserId).HasMaxLength(450);
                entity.Property(x => x.Reason).HasMaxLength(1000);
                entity.Property(x => x.RequestedAtUtc).HasDefaultValueSql("now() at time zone 'utc'");
                if (Database.IsNpgsql())
                {
                    entity.Property(x => x.RequestedAtUtc).HasColumnType("timestamp with time zone");
                    entity.Property(x => x.ApprovedAtUtc).HasColumnType("timestamp with time zone");
                    entity.Property(x => x.RejectedAtUtc).HasColumnType("timestamp with time zone");
                }
                else if (Database.IsSqlServer())
                {
                    entity.Property(x => x.RequestedAtUtc).HasDefaultValueSql("GETUTCDATE()");
                }
                else
                {
                    entity.Property(x => x.RequestedAtUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                }

                entity.HasOne(x => x.Activity)
                    .WithMany(x => x.DeleteRequests)
                    .HasForeignKey(x => x.ActivityId)
                    .OnDelete(DeleteBehavior.Cascade);

                entity.HasOne(x => x.RequestedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.RequestedByUserId)
                    .OnDelete(DeleteBehavior.Restrict);

                entity.HasOne(x => x.ApprovedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.ApprovedByUserId)
                    .OnDelete(DeleteBehavior.Restrict);

                entity.HasOne(x => x.RejectedByUser)
                    .WithMany()
                    .HasForeignKey(x => x.RejectedByUserId)
                    .OnDelete(DeleteBehavior.Restrict);

                entity.HasIndex(x => x.RequestedAtUtc)
                    .HasDatabaseName("IX_ActivityDeleteRequests_RequestedAtUtc");

                var pendingIndex = entity.HasIndex(x => x.ActivityId)
                    .HasDatabaseName("UX_ActivityDeleteRequests_ActivityId_Pending")
                    .IsUnique();

                if (Database.IsNpgsql())
                {
                    pendingIndex.HasFilter("\"ApprovedAtUtc\" IS NULL AND \"RejectedAtUtc\" IS NULL");
                }
                else if (Database.IsSqlServer())
                {
                    pendingIndex.HasFilter("[ApprovedAtUtc] IS NULL AND [RejectedAtUtc] IS NULL");
                }
                else
                {
                    pendingIndex.HasFilter("ApprovedAtUtc IS NULL AND RejectedAtUtc IS NULL");
                }
            });

            builder.Entity<TrainingDeleteRequest>(entity =>
            {
                ConfigureRowVersion(entity);
                entity.ToTable("TrainingDeleteRequests");
                entity.Property(x => x.RequestedByUserId).HasMaxLength(450).IsRequired();
                entity.Property(x => x.DecidedByUserId).HasMaxLength(450);
                entity.Property(x => x.Reason).HasMaxLength(1000).IsRequired();
                entity.Property(x => x.DecisionNotes).HasMaxLength(1000);
                entity.Property(x => x.Status)
                    .HasConversion<string>()
                    .HasMaxLength(32)
                    .IsRequired();
                entity.Property(x => x.RequestedAtUtc).HasDefaultValueSql("now() at time zone 'utc'");
                if (Database.IsNpgsql())
                {
                    entity.Property(x => x.RequestedAtUtc).HasColumnType("timestamp with time zone");
                    entity.Property(x => x.DecidedAtUtc).HasColumnType("timestamp with time zone");
                }
                else if (Database.IsSqlServer())
                {
                    entity.Property(x => x.RequestedAtUtc).HasDefaultValueSql("GETUTCDATE()");
                }
                else
                {
                    entity.Property(x => x.RequestedAtUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
                }

                entity.HasIndex(x => x.TrainingId).HasDatabaseName("IX_TrainingDeleteRequests_TrainingId");
                entity.HasIndex(x => x.Status).HasDatabaseName("IX_TrainingDeleteRequests_Status");
            });

            builder.Entity<UserNotificationPreference>(e =>
            {
                e.HasKey(x => new { x.UserId, x.Kind });
                e.Property(x => x.UserId).HasMaxLength(450).IsRequired();
            });

            builder.Entity<UserProjectMute>(e =>
            {
                e.HasKey(x => new { x.UserId, x.ProjectId });
                e.Property(x => x.UserId).HasMaxLength(450).IsRequired();
                e.HasOne<Project>()
                    .WithMany()
                    .HasForeignKey(x => x.ProjectId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            // Chat. No foreign keys to AspNetUsers: chat history must survive account removal,
            // and user deletion must never be blocked by someone's message history.
            builder.Entity<ChatConversation>(e =>
            {
                e.ToTable("ChatConversations", t =>
                {
                    t.HasCheckConstraint("CK_ChatConversations_Kind", "\"Kind\" IN ('Direct','Group')");
                    // A direct conversation is keyed by its pair; a group has a name and a manager.
                    t.HasCheckConstraint(
                        "CK_ChatConversations_Shape",
                        "(\"Kind\" = 'Direct' AND \"DirectKey\" IS NOT NULL AND \"Title\" IS NULL) OR " +
                        "(\"Kind\" = 'Group' AND \"DirectKey\" IS NULL AND \"Title\" IS NOT NULL)");
                });
                e.Property(x => x.Kind).HasMaxLength(16).IsRequired();
                e.Property(x => x.DirectKey).HasMaxLength(901);
                e.Property(x => x.Title).HasMaxLength(ChatConversation.MaxTitleLength);
                e.Property(x => x.ManagerUserId).HasMaxLength(450);
                e.HasIndex(x => x.DirectKey).IsUnique();
            });

            builder.Entity<ChatParticipant>(e =>
            {
                e.HasKey(x => new { x.ConversationId, x.UserId });
                e.Property(x => x.UserId).HasMaxLength(450).IsRequired();
                // A database default: a build from before the column still adds members.
                e.Property(x => x.IsMuted).HasDefaultValue(false);
                e.HasIndex(x => x.UserId);
                e.HasOne(x => x.Conversation)
                    .WithMany(x => x.Participants)
                    .HasForeignKey(x => x.ConversationId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ChatUserStatus>(e =>
            {
                e.HasKey(x => x.UserId);
                e.Property(x => x.UserId).HasMaxLength(450);
                e.Property(x => x.Message).HasMaxLength(ChatUserStatus.MaxMessageLength).IsRequired();
            });

            builder.Entity<ChatUserSetting>(e =>
            {
                e.HasKey(x => x.UserId);
                e.Property(x => x.UserId).HasMaxLength(450);
                e.Property(x => x.DoNotDisturbStatus).HasMaxLength(ChatUserStatus.MaxMessageLength);
            });

            builder.Entity<ChatMessage>(e =>
            {
                e.Property(x => x.SenderUserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.Body).HasMaxLength(ChatMessage.MaxBodyLength).IsRequired();
                e.HasIndex(x => new { x.ConversationId, x.Id });
                // Catching up on unsent messages after the live connection was down: only the few
                // unsent rows of the person's conversations, not every message in them. (Message
                // search has a trigram index on lower("Body"), created by the migration alone:
                // IX_ChatMessages_BodyTrgm.)
                e.HasIndex(x => new { x.ConversationId, x.UnsentUtc }).HasFilter("\"UnsentUtc\" IS NOT NULL");
                e.HasIndex(x => new { x.SenderUserId, x.ClientMessageId }).IsUnique();
                // An unsent message keeps its row (so ids, read markers and ticks stay consistent)
                // but loses its text.
                e.ToTable(t =>
                {
                    t.HasCheckConstraint(
                        "CK_ChatMessages_UnsentHasNoBody",
                        "\"UnsentUtc\" IS NULL OR \"Body\" = ''");
                    t.HasCheckConstraint(
                        "CK_ChatMessages_Event",
                        "\"EventKind\" IS NULL OR (\"EventKind\" IN ('Created','Added','Removed','Left','Renamed') AND \"Body\" = '')");
                });
                e.Property(x => x.EventKind).HasMaxLength(16);
                e.Property(x => x.EventData).HasMaxLength(ChatGroupEvent.MaxDataLength);
                e.HasOne(x => x.Conversation)
                    .WithMany()
                    .HasForeignKey(x => x.ConversationId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ChatMessageReaction>(e =>
            {
                e.HasKey(x => new { x.MessageId, x.UserId, x.Kind });
                e.Property(x => x.UserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.Kind).HasMaxLength(ChatReactionKind.MaxLength).IsRequired();
                e.ToTable(t => t.HasCheckConstraint(
                    "CK_ChatMessageReactions_Kind",
                    "\"Kind\" IN ('like','noted','looking')"));
                e.HasOne(x => x.Message)
                    .WithMany()
                    .HasForeignKey(x => x.MessageId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ChatMessageMention>(e =>
            {
                e.HasKey(x => new { x.MessageId, x.UserId });
                e.Property(x => x.UserId).HasMaxLength(450).IsRequired();
                e.HasOne(x => x.Message)
                    .WithMany()
                    .HasForeignKey(x => x.MessageId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ChatAttachment>(e =>
            {
                e.Property(x => x.UploaderUserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.StorageKey).HasMaxLength(260).IsRequired();
                e.Property(x => x.ThumbnailKey).HasMaxLength(260);
                e.Property(x => x.FileName).HasMaxLength(ChatAttachment.MaxFileNameLength).IsRequired();
                e.Property(x => x.ContentType).HasMaxLength(128).IsRequired();
                e.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
                e.Property(x => x.RemovalReason).HasMaxLength(ChatAttachmentRemovalReason.MaxLength);
                e.Property(x => x.RemovedByUserId).HasMaxLength(450);
                e.HasIndex(x => x.RemovalBatchId);
                e.Ignore(x => x.IsImage);
                // The allowance: the sizes of a person's kept files.
                e.HasIndex(x => new { x.UploaderUserId, x.RemovedUtc });
                e.HasIndex(x => x.MessageId);
                // The clean-up job: removed files not yet deleted, uploads never sent.
                e.HasIndex(x => new { x.RemovedUtc, x.PurgedUtc });
                e.HasIndex(x => x.StorageKey).IsUnique();
                e.ToTable(t => t.HasCheckConstraint("CK_ChatAttachments_Size", "\"SizeBytes\" > 0"));
                e.HasOne(x => x.Message)
                    .WithMany()
                    .HasForeignKey(x => x.MessageId)
                    .OnDelete(DeleteBehavior.Cascade);
            });
        }

        public override int SaveChanges(bool acceptAllChangesOnSuccess)
        {
            PrepareRowVersionValues();
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }

        public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
        {
            PrepareRowVersionValues();
            return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        private void PrepareRowVersionValues()
        {
            foreach (var entry in ChangeTracker.Entries())
            {
                if (entry.State != EntityState.Added && entry.State != EntityState.Modified)
                {
                    continue;
                }

                foreach (var property in entry.Properties)
                {
                    if (!property.Metadata.IsConcurrencyToken || property.Metadata.ClrType != typeof(byte[]))
                    {
                        continue;
                    }

                    var needsValue = entry.State == EntityState.Added
                        ? property.CurrentValue is not byte[] bytes || bytes.Length == 0
                        : true;

                    if (!needsValue)
                    {
                        continue;
                    }

                    property.CurrentValue = Guid.NewGuid().ToByteArray();

                    if (entry.State == EntityState.Modified)
                    {
                        property.IsModified = true;
                    }
                }
            }
        }

        private static void ConfigureRowVersion<TEntity>(EntityTypeBuilder<TEntity> builder) where TEntity : class
        {
            var rowVersion = builder.Property<byte[]>(nameof(Project.RowVersion));
            rowVersion.HasColumnType("bytea");
            rowVersion.IsRequired();
            rowVersion.IsConcurrencyToken();
            rowVersion.ValueGeneratedNever();
            rowVersion.Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Save);
            rowVersion.Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Save);
        }
    }
}
