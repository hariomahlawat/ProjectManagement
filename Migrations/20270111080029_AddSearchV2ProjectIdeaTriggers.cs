using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectManagement.Data;

#nullable disable

namespace ProjectManagement.Migrations
{
    /// <summary>
    /// Search V2 also finds project ideas. Additive: a change to an idea, or to its remarks,
    /// notes or files, queues the idea, and a changed "FullName" or "Rank" queues the ideas that
    /// user is assigned to. They only insert work items through the existing
    /// <c>search_v2_enqueue</c>. No table or data changes. Hand-written because the model
    /// snapshot lags the model.
    /// </summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20270111080029_AddSearchV2ProjectIdeaTriggers")]
    public partial class AddSearchV2ProjectIdeaTriggers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            if (!string.Equals(ActiveProvider, "Npgsql.EntityFrameworkCore.PostgreSQL", StringComparison.Ordinal))
            {
                return;
            }

            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS "TR_SearchV2_ProjectIdeas" ON "ProjectIdeas";
                CREATE TRIGGER "TR_SearchV2_ProjectIdeas"
                    AFTER INSERT OR UPDATE OR DELETE ON "ProjectIdeas"
                    FOR EACH ROW EXECUTE FUNCTION search_v2_enqueue_row('ProjectIdea', 'Id');

                DROP TRIGGER IF EXISTS "TR_SearchV2_ProjectIdeaComments" ON "ProjectIdeaComments";
                CREATE TRIGGER "TR_SearchV2_ProjectIdeaComments"
                    AFTER INSERT OR UPDATE OR DELETE ON "ProjectIdeaComments"
                    FOR EACH ROW EXECUTE FUNCTION search_v2_enqueue_row('ProjectIdea', 'ProjectIdeaId');

                DROP TRIGGER IF EXISTS "TR_SearchV2_ProjectIdeaNotes" ON "ProjectIdeaNotes";
                CREATE TRIGGER "TR_SearchV2_ProjectIdeaNotes"
                    AFTER INSERT OR UPDATE OR DELETE ON "ProjectIdeaNotes"
                    FOR EACH ROW EXECUTE FUNCTION search_v2_enqueue_row('ProjectIdea', 'ProjectIdeaId');

                DROP TRIGGER IF EXISTS "TR_SearchV2_ProjectIdeaDocuments" ON "ProjectIdeaDocuments";
                CREATE TRIGGER "TR_SearchV2_ProjectIdeaDocuments"
                    AFTER INSERT OR UPDATE OR DELETE ON "ProjectIdeaDocuments"
                    FOR EACH ROW EXECUTE FUNCTION search_v2_enqueue_row('ProjectIdea', 'ProjectIdeaId');

                CREATE OR REPLACE FUNCTION search_v2_enqueue_officer_ideas()
                RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                DECLARE
                    idea_id integer;
                BEGIN
                    FOR idea_id IN
                        SELECT "Id" FROM "ProjectIdeas"
                        WHERE ("AssignedProjectOfficerUserId" = NEW."Id" OR "AssignedHodUserId" = NEW."Id")
                          AND NOT "IsDeleted"
                        ORDER BY "Id"
                    LOOP
                        PERFORM search_v2_enqueue('ProjectIdea', idea_id::text);
                    END LOOP;
                    RETURN NEW;
                END;
                $$;

                DROP TRIGGER IF EXISTS "TR_SearchV2_OfficerProjectIdeas" ON "AspNetUsers";
                CREATE TRIGGER "TR_SearchV2_OfficerProjectIdeas"
                    AFTER UPDATE OF "FullName", "Rank" ON "AspNetUsers"
                    FOR EACH ROW
                    WHEN (OLD."FullName" IS DISTINCT FROM NEW."FullName" OR OLD."Rank" IS DISTINCT FROM NEW."Rank")
                    EXECUTE FUNCTION search_v2_enqueue_officer_ideas();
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
                DROP TRIGGER IF EXISTS "TR_SearchV2_OfficerProjectIdeas" ON "AspNetUsers";
                DROP FUNCTION IF EXISTS search_v2_enqueue_officer_ideas();
                DROP TRIGGER IF EXISTS "TR_SearchV2_ProjectIdeaDocuments" ON "ProjectIdeaDocuments";
                DROP TRIGGER IF EXISTS "TR_SearchV2_ProjectIdeaNotes" ON "ProjectIdeaNotes";
                DROP TRIGGER IF EXISTS "TR_SearchV2_ProjectIdeaComments" ON "ProjectIdeaComments";
                DROP TRIGGER IF EXISTS "TR_SearchV2_ProjectIdeas" ON "ProjectIdeas";
                """);
        }
    }
}
