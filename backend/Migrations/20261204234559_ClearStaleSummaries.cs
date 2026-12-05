using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Journal.Migrations
{
    /// <inheritdoc />
    public partial class ClearStaleSummaries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Summaries of an earlier version of their entry are no longer kept: drop the ones
            // already stored, and mark those entries for the AI to summarize again (for people
            // who have AI summaries on). Nothing the person wrote is touched.
            migrationBuilder.Sql(Sql);
        }

        /// <summary>The clean-up itself (public so a test can check what it does).</summary>
        public const string Sql = """
                UPDATE "EntryAiData" AS a
                SET "SummaryEncrypted" = NULL, "ProcessedHash" = NULL
                FROM "Entries" AS e
                WHERE a."EntryId" = e."Id"
                  AND a."SummaryEncrypted" IS NOT NULL
                  AND a."ProcessedHash" IS DISTINCT FROM e."ContentHash";
                """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to undo: the summaries were out of date.
        }
    }
}
