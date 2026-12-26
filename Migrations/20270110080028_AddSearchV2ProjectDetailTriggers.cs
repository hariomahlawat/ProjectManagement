using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectManagement.Data;

#nullable disable

namespace ProjectManagement.Migrations
{
    /// <summary>
    /// Search V2 also finds projects by Project Officer, HoD, slide key points and remarks.
    /// Additive: a changed key point queues its project, a changed remark queues its project's
    /// "ProjectRemarks" row, and a changed "FullName" or "Rank" queues the projects that user
    /// leads or heads. All three only insert work items through the existing
    /// <c>search_v2_enqueue</c>. No table or data changes. Hand-written because the model
    /// snapshot lags the model.
    /// </summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20270110080028_AddSearchV2ProjectDetailTriggers")]
    public partial class AddSearchV2ProjectDetailTriggers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            if (!string.Equals(ActiveProvider, "Npgsql.EntityFrameworkCore.PostgreSQL", StringComparison.Ordinal))
            {
                return;
            }

            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS "TR_SearchV2_ProjectKeyPoints" ON "ProjectKeyPoints";
                CREATE TRIGGER "TR_SearchV2_ProjectKeyPoints"
                    AFTER INSERT OR UPDATE OR DELETE ON "ProjectKeyPoints"
                    FOR EACH ROW EXECUTE FUNCTION search_v2_enqueue_row('Project', 'ProjectId');

                DROP TRIGGER IF EXISTS "TR_SearchV2_Remarks" ON "Remarks";
                CREATE TRIGGER "TR_SearchV2_Remarks"
                    AFTER INSERT OR UPDATE OR DELETE ON "Remarks"
                    FOR EACH ROW EXECUTE FUNCTION search_v2_enqueue_row('ProjectRemarks', 'ProjectId');

                CREATE OR REPLACE FUNCTION search_v2_enqueue_officer_projects()
                RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                DECLARE
                    project_id integer;
                BEGIN
                    FOR project_id IN
                        SELECT "Id" FROM "Projects"
                        WHERE ("LeadPoUserId" = NEW."Id" OR "HodUserId" = NEW."Id")
                          AND NOT "IsDeleted" AND NOT "IsArchived"
                        ORDER BY "Id"
                    LOOP
                        PERFORM search_v2_enqueue('Project', project_id::text);
                    END LOOP;
                    RETURN NEW;
                END;
                $$;

                DROP TRIGGER IF EXISTS "TR_SearchV2_OfficerProjects" ON "AspNetUsers";
                CREATE TRIGGER "TR_SearchV2_OfficerProjects"
                    AFTER UPDATE OF "FullName", "Rank" ON "AspNetUsers"
                    FOR EACH ROW
                    WHEN (OLD."FullName" IS DISTINCT FROM NEW."FullName" OR OLD."Rank" IS DISTINCT FROM NEW."Rank")
                    EXECUTE FUNCTION search_v2_enqueue_officer_projects();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            if (!string.Equals(ActiveProvider, "Npgsql.EntityFrameworkCore.PostgreSQL", StringComparison.Ordinal))
            {
                return;
            }

            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS "TR_SearchV2_OfficerProjects" ON "AspNetUsers";
                DROP FUNCTION IF EXISTS search_v2_enqueue_officer_projects();
                DROP TRIGGER IF EXISTS "TR_SearchV2_Remarks" ON "Remarks";
                DROP TRIGGER IF EXISTS "TR_SearchV2_ProjectKeyPoints" ON "ProjectKeyPoints";
                """);
        }
    }
}
