using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ProjectManagement.Data;

#nullable disable

namespace ProjectManagement.Migrations
{
    /// <summary>
    /// Document Repository search. Two gaps: renaming an office or a document type left its
    /// documents findable by the old name only, and text longer than PostgreSQL's 1 MB limit for
    /// one tsvector would make saving fail once the full text of long PDFs is kept
    /// (<see cref="Services.Ocr.OcrTextLimiter.MaxDocumentTextLength"/>).
    ///
    /// Functions and triggers only, no table changes; older builds of PRISM work with them
    /// unchanged. Documents whose search vector is out of date are rebuilt once. Hand-written
    /// because the model snapshot lags the model.
    /// </summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20270109080027_RefreshDocRepoSearchText")]
    public partial class RefreshDocRepoSearchText : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            if (!string.Equals(ActiveProvider, "Npgsql.EntityFrameworkCore.PostgreSQL", StringComparison.Ordinal))
            {
                return;
            }

            // Indexes as much of a body as fits: PostgreSQL refuses a tsvector over 1 MB, so a body
            // with too many different words is halved until it fits. 900,000 bytes leaves room for
            // the title and names joined to it.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION search_body_tsvector(p_config regconfig, p_text text)
                RETURNS tsvector
                LANGUAGE plpgsql
                STABLE
                AS $$
                DECLARE
                    v_text   text := COALESCE(p_text, '');
                    v_vector tsvector;
                BEGIN
                    LOOP
                        BEGIN
                            v_vector := to_tsvector(p_config, v_text);
                            IF octet_length(tsvectorsend(v_vector)) <= 900000 THEN
                                RETURN v_vector;
                            END IF;
                        EXCEPTION WHEN program_limit_exceeded THEN
                            NULL;
                        END;
                        v_text := left(v_text, length(v_text) / 2);
                    END LOOP;
                END;
                $$;

                -- Whether a search matches the document's own text (weight D of its vector), so the
                -- search page need not read whole bodies to say so.
                CREATE OR REPLACE FUNCTION docrepo_body_matches(p_vector tsvector, p_query tsquery)
                RETURNS boolean
                LANGUAGE sql
                IMMUTABLE
                AS $$ SELECT ts_filter(p_vector, '{d}') @@ p_query $$;

                -- What ts_headline reads for a search snippet; it parses all it is given. Of a long
                -- document it gets 200,000 characters from just before the first place the word
                -- stands, but only if the search really matches in them: the word may be one that
                -- search ignores ("the") or part of another word. Otherwise it gets everything.
                CREATE OR REPLACE FUNCTION docrepo_snippet_source(p_text text, p_term text, p_query tsquery)
                RETURNS text
                LANGUAGE plpgsql
                STABLE
                AS $$
                DECLARE
                    v_hit    integer;
                    v_window text;
                BEGIN
                    IF p_term = '' OR length(p_text) <= 200000 THEN
                        RETURN p_text;
                    END IF;
                    v_hit := strpos(lower(p_text), p_term);
                    IF v_hit > 0 THEN
                        v_window := substr(p_text, greatest(1, v_hit - 500), 200000);
                        IF search_body_tsvector('english', v_window) @@ p_query THEN
                            RETURN v_window;
                        END IF;
                    END IF;
                    RETURN p_text;
                END;
                $$;

                CREATE OR REPLACE FUNCTION docrepo_documents_build_search_vector(
                    p_document_id uuid,
                    p_subject text,
                    p_received_from text,
                    p_office_category_id integer,
                    p_document_category_id integer)
                RETURNS tsvector
                LANGUAGE plpgsql
                AS $$
                DECLARE
                    v_office_name   text;
                    v_category_name text;
                    v_tag_names     text;
                    v_ocr           text;
                BEGIN
                    SELECT "Name" INTO v_office_name FROM "OfficeCategories" WHERE "Id" = p_office_category_id;
                    SELECT "Name" INTO v_category_name FROM "DocumentCategories" WHERE "Id" = p_document_category_id;

                    SELECT string_agg(t."Name", ' ')
                    INTO v_tag_names
                    FROM "DocumentTags" dt
                    JOIN "Tags" t ON t."Id" = dt."TagId"
                    WHERE dt."DocumentId" = p_document_id;

                    SELECT "OcrText"
                    INTO v_ocr
                    FROM "DocRepoDocumentTexts"
                    WHERE "DocumentId" = p_document_id;

                    RETURN
                        setweight(to_tsvector('english', coalesce(p_subject, '')), 'A') ||
                        setweight(to_tsvector('english', coalesce(p_received_from, '')), 'A') ||
                        setweight(to_tsvector('english', coalesce(v_tag_names, '')), 'B') ||
                        setweight(to_tsvector('english', concat_ws(' ', v_office_name, v_category_name)), 'C') ||
                        setweight(search_body_tsvector('english', v_ocr), 'D');
                END;
                $$;
                """);

            // Rebuild the vector only when one of its own columns is set. Text and tags have their
            // own triggers, and status changes (every OCR claim) need not index a long body again.
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS docrepo_documents_search_vector_before ON "Documents";
                CREATE TRIGGER docrepo_documents_search_vector_before
                    BEFORE INSERT OR UPDATE OF "Subject", "ReceivedFrom", "OfficeCategoryId", "DocumentCategoryId"
                    ON "Documents"
                    FOR EACH ROW
                    EXECUTE FUNCTION docrepo_documents_search_vector_trigger();
                """);

            // A rename reaches the documents that carry the name. Updating "Documents" also queues
            // them for PRISM's main search, through its own trigger on that table.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION docrepo_list_rename_search_vector_trigger()
                RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    UPDATE "Documents" d
                    SET "SearchVector" = docrepo_documents_build_search_vector(
                        d."Id", d."Subject", d."ReceivedFrom", d."OfficeCategoryId", d."DocumentCategoryId")
                    WHERE (TG_TABLE_NAME = 'OfficeCategories' AND d."OfficeCategoryId" = NEW."Id")
                       OR (TG_TABLE_NAME = 'DocumentCategories' AND d."DocumentCategoryId" = NEW."Id");
                    RETURN NULL;
                END;
                $$;

                DROP TRIGGER IF EXISTS docrepo_office_rename_search_vector_after ON "OfficeCategories";
                CREATE TRIGGER docrepo_office_rename_search_vector_after
                    AFTER UPDATE OF "Name" ON "OfficeCategories"
                    FOR EACH ROW
                    WHEN (OLD."Name" IS DISTINCT FROM NEW."Name")
                    EXECUTE FUNCTION docrepo_list_rename_search_vector_trigger();

                DROP TRIGGER IF EXISTS docrepo_type_rename_search_vector_after ON "DocumentCategories";
                CREATE TRIGGER docrepo_type_rename_search_vector_after
                    AFTER UPDATE OF "Name" ON "DocumentCategories"
                    FOR EACH ROW
                    WHEN (OLD."Name" IS DISTINCT FROM NEW."Name")
                    EXECUTE FUNCTION docrepo_list_rename_search_vector_trigger();
                """);

            // PRISM's main search indexes the same bodies, so it needs the same limit.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION search_v2_refresh_vectors()
                RETURNS trigger
                LANGUAGE plpgsql
                AS $$
                BEGIN
                    NEW."SearchVectorSimple" :=
                        setweight(to_tsvector('simple', COALESCE(NEW."Title", '')), 'A') ||
                        setweight(to_tsvector('simple', COALESCE(NEW."IdentifierText", '')), 'A') ||
                        setweight(to_tsvector('simple', COALESCE(NEW."AliasText", '')), 'B') ||
                        setweight(to_tsvector('simple', COALESCE(NEW."StructuredText", '')), 'B') ||
                        setweight(to_tsvector('simple', COALESCE(NEW."Subtitle", '')), 'C');

                    NEW."SearchVectorEnglish" :=
                        setweight(to_tsvector('english', COALESCE(NEW."Title", '')), 'A') ||
                        setweight(to_tsvector('english', COALESCE(NEW."StructuredText", '')), 'B') ||
                        setweight(search_body_tsvector('english', NEW."NarrativeText"), 'C');
                    RETURN NEW;
                END;
                $$;
                """);

            // Documents still indexed under an old office or type name.
            migrationBuilder.Sql("""
                UPDATE "Documents" d
                SET "SearchVector" = fresh.vector
                FROM (
                    SELECT "Id", docrepo_documents_build_search_vector(
                        "Id", "Subject", "ReceivedFrom", "OfficeCategoryId", "DocumentCategoryId") AS vector
                    FROM "Documents"
                ) fresh
                WHERE fresh."Id" = d."Id" AND d."SearchVector" IS DISTINCT FROM fresh.vector;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            if (!string.Equals(ActiveProvider, "Npgsql.EntityFrameworkCore.PostgreSQL", StringComparison.Ordinal))
            {
                return;
            }

            // The builder and the main search keep using search_body_tsvector: with text of any
            // length already stored, going back to a plain to_tsvector could make saves fail.
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS docrepo_office_rename_search_vector_after ON "OfficeCategories";
                DROP TRIGGER IF EXISTS docrepo_type_rename_search_vector_after ON "DocumentCategories";
                DROP FUNCTION IF EXISTS docrepo_list_rename_search_vector_trigger();

                DROP TRIGGER IF EXISTS docrepo_documents_search_vector_before ON "Documents";
                CREATE TRIGGER docrepo_documents_search_vector_before
                    BEFORE INSERT OR UPDATE ON "Documents"
                    FOR EACH ROW
                    EXECUTE FUNCTION docrepo_documents_search_vector_trigger();
                """);
        }
    }
}
