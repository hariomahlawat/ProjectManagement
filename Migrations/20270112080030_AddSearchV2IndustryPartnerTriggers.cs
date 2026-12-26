using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectManagement.Data;

#nullable disable

namespace ProjectManagement.Migrations
{
    /// <summary>
    /// Search V2 also finds industry partners. Additive: a change to an organisation, or to its
    /// contacts, linked projects or files, queues the organisation through the existing
    /// <c>search_v2_enqueue_row</c>. No table or data changes. Hand-written because the model
    /// snapshot lags the model.
    /// </summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20270112080030_AddSearchV2IndustryPartnerTriggers")]
    public partial class AddSearchV2IndustryPartnerTriggers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            if (!string.Equals(ActiveProvider, "Npgsql.EntityFrameworkCore.PostgreSQL", StringComparison.Ordinal))
            {
                return;
            }

            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS "TR_SearchV2_IndustryPartners" ON "IndustryPartners";
                CREATE TRIGGER "TR_SearchV2_IndustryPartners"
                    AFTER INSERT OR UPDATE OR DELETE ON "IndustryPartners"
                    FOR EACH ROW EXECUTE FUNCTION search_v2_enqueue_row('IndustryPartner', 'Id');

                DROP TRIGGER IF EXISTS "TR_SearchV2_IndustryPartnerContacts" ON "IndustryPartnerContacts";
                CREATE TRIGGER "TR_SearchV2_IndustryPartnerContacts"
                    AFTER INSERT OR UPDATE OR DELETE ON "IndustryPartnerContacts"
                    FOR EACH ROW EXECUTE FUNCTION search_v2_enqueue_row('IndustryPartner', 'IndustryPartnerId');

                DROP TRIGGER IF EXISTS "TR_SearchV2_IndustryPartnerProjects" ON "IndustryPartnerProjects";
                CREATE TRIGGER "TR_SearchV2_IndustryPartnerProjects"
                    AFTER INSERT OR UPDATE OR DELETE ON "IndustryPartnerProjects"
                    FOR EACH ROW EXECUTE FUNCTION search_v2_enqueue_row('IndustryPartner', 'IndustryPartnerId');

                DROP TRIGGER IF EXISTS "TR_SearchV2_IndustryPartnerAttachments" ON "IndustryPartnerAttachments";
                CREATE TRIGGER "TR_SearchV2_IndustryPartnerAttachments"
                    AFTER INSERT OR UPDATE OR DELETE ON "IndustryPartnerAttachments"
                    FOR EACH ROW EXECUTE FUNCTION search_v2_enqueue_row('IndustryPartner', 'IndustryPartnerId');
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
                DROP TRIGGER IF EXISTS "TR_SearchV2_IndustryPartnerAttachments" ON "IndustryPartnerAttachments";
                DROP TRIGGER IF EXISTS "TR_SearchV2_IndustryPartnerProjects" ON "IndustryPartnerProjects";
                DROP TRIGGER IF EXISTS "TR_SearchV2_IndustryPartnerContacts" ON "IndustryPartnerContacts";
                DROP TRIGGER IF EXISTS "TR_SearchV2_IndustryPartners" ON "IndustryPartners";
                """);
        }
    }
}
