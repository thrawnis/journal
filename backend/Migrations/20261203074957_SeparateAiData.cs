using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Journal.Migrations
{
    /// <inheritdoc />
    public partial class SeparateAiData : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EntryAiData",
                columns: table => new
                {
                    EntryId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<string>(type: "text", nullable: false),
                    SummaryEncrypted = table.Column<string>(type: "text", nullable: true),
                    EmbeddingEncrypted = table.Column<string>(type: "text", nullable: true),
                    EmbeddingModel = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ProcessedHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ProcessedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    AttemptAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Error = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    RejectedTagsEncrypted = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EntryAiData", x => x.EntryId);
                    table.ForeignKey(
                        name: "FK_EntryAiData_Entries_EntryId",
                        column: x => x.EntryId,
                        principalTable: "Entries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EntryAiData_UserId",
                table: "EntryAiData",
                column: "UserId");

            // Move any AI data that's already there into its own table, then
            // drop it from the entries. Encrypted values are copied as they are
            // (same key, same purpose), so nothing needs re-encrypting.
            migrationBuilder.Sql("""
                INSERT INTO "EntryAiData" ("EntryId", "UserId", "SummaryEncrypted", "EmbeddingEncrypted", "EmbeddingModel",
                    "ProcessedHash", "ProcessedAt", "AttemptAt", "Error", "RejectedTagsEncrypted")
                SELECT "Id", "UserId", "SummaryEncrypted", "EmbeddingEncrypted", "EmbeddingModel",
                    "AiProcessedHash", "AiProcessedAt", "AiAttemptAt", "AiError", "AiRejectedTagsEncrypted"
                FROM "Entries"
                WHERE "SummaryEncrypted" IS NOT NULL OR "EmbeddingEncrypted" IS NOT NULL OR "AiProcessedHash" IS NOT NULL
                   OR "AiAttemptAt" IS NOT NULL OR "AiError" IS NOT NULL OR "AiRejectedTagsEncrypted" IS NOT NULL;
                """);

            migrationBuilder.DropColumn(
                name: "AiAttemptAt",
                table: "Entries");

            migrationBuilder.DropColumn(
                name: "AiError",
                table: "Entries");

            migrationBuilder.DropColumn(
                name: "AiProcessedAt",
                table: "Entries");

            migrationBuilder.DropColumn(
                name: "AiProcessedHash",
                table: "Entries");

            migrationBuilder.DropColumn(
                name: "AiRejectedTagsEncrypted",
                table: "Entries");

            migrationBuilder.DropColumn(
                name: "EmbeddingEncrypted",
                table: "Entries");

            migrationBuilder.DropColumn(
                name: "EmbeddingModel",
                table: "Entries");

            migrationBuilder.DropColumn(
                name: "SummaryEncrypted",
                table: "Entries");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "AiAttemptAt",
                table: "Entries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiError",
                table: "Entries",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "AiProcessedAt",
                table: "Entries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiProcessedHash",
                table: "Entries",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiRejectedTagsEncrypted",
                table: "Entries",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EmbeddingEncrypted",
                table: "Entries",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EmbeddingModel",
                table: "Entries",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SummaryEncrypted",
                table: "Entries",
                type: "text",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE "Entries" e SET
                    "SummaryEncrypted" = a."SummaryEncrypted", "EmbeddingEncrypted" = a."EmbeddingEncrypted",
                    "EmbeddingModel" = a."EmbeddingModel", "AiProcessedHash" = a."ProcessedHash", "AiProcessedAt" = a."ProcessedAt",
                    "AiAttemptAt" = a."AttemptAt", "AiError" = a."Error", "AiRejectedTagsEncrypted" = a."RejectedTagsEncrypted"
                FROM "EntryAiData" a WHERE a."EntryId" = e."Id";
                """);

            migrationBuilder.DropTable(
                name: "EntryAiData");
        }
    }
}
