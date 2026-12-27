using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectManagement.Data;

#nullable disable

namespace ProjectManagement.Migrations
{
    /// <summary>
    /// Chat (docs/ux/chat-improvements.md, PR 7). Additive only:
    /// "ChatParticipants"."IsMuted" (false for every existing row; a database default, so a build
    /// that does not know the column still inserts members), a new table "ChatUserSettings" (do
    /// not disturb), and two indexes on "ChatMessages": a partial one on
    /// ("ConversationId", "UnsentUtc") for catching up on unsent messages, and, on PostgreSQL, a
    /// trigram index on lower("Body") for message search (pg_trgm, as Search already uses). No
    /// existing row changes. The indexes are built inside the migration: quick while the table
    /// is small (about 18 s per million messages when measured on a development PC). The previous
    /// build does not start against the migrated database (startup refuses a migration it does not
    /// know): going back follows the rollback SOP, a database restore or this migration's Down,
    /// which drops the mute marks and do-not-disturb times (messages are untouched). Hand-written,
    /// with the model snapshot updated for the chat tables (ChatModelSnapshotTests).
    /// </summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20270113080031_AddChatSettingsAndIndexes")]
    public partial class AddChatSettingsAndIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsMuted",
                table: "ChatParticipants",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "ChatUserSettings",
                columns: table => new
                {
                    UserId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    DoNotDisturbUntilUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DoNotDisturbStatus = table.Column<string>(type: "character varying(140)", maxLength: 140, nullable: true),
                    UpdatedUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChatUserSettings", x => x.UserId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ChatMessages_ConversationId_UnsentUtc",
                table: "ChatMessages",
                columns: new[] { "ConversationId", "UnsentUtc" },
                filter: "\"UnsentUtc\" IS NOT NULL");

            if (string.Equals(ActiveProvider, "Npgsql.EntityFrameworkCore.PostgreSQL", StringComparison.Ordinal))
            {
                migrationBuilder.Sql("""
                    CREATE EXTENSION IF NOT EXISTS pg_trgm;
                    CREATE INDEX IF NOT EXISTS "IX_ChatMessages_BodyTrgm" ON "ChatMessages" USING GIN (lower("Body") gin_trgm_ops);
                    """);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            if (string.Equals(ActiveProvider, "Npgsql.EntityFrameworkCore.PostgreSQL", StringComparison.Ordinal))
            {
                migrationBuilder.Sql("""DROP INDEX IF EXISTS "IX_ChatMessages_BodyTrgm";""");
            }

            migrationBuilder.DropIndex(name: "IX_ChatMessages_ConversationId_UnsentUtc", table: "ChatMessages");

            migrationBuilder.DropTable(name: "ChatUserSettings");

            migrationBuilder.DropColumn(name: "IsMuted", table: "ChatParticipants");
        }
    }
}
