using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Journal.Migrations
{
    /// <inheritdoc />
    public partial class DayRatingsAndRanges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // A day can now have several entries, so the one-entry-per-day index goes.
            migrationBuilder.DropIndex(
                name: "IX_Entries_UserId_Day",
                table: "Entries");

            // Ratings move from the day's entry to the day itself.
            migrationBuilder.CreateTable(
                name: "DayRatings",
                columns: table => new
                {
                    UserId = table.Column<string>(type: "text", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    MoodEncrypted = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DayRatings", x => new { x.UserId, x.Date });
                    table.ForeignKey(
                        name: "FK_DayRatings_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            // The ciphertext is bound to its purpose only, so it moves as it is (still encrypted).
            // A live entry's rating wins over a trashed one's.
            migrationBuilder.Sql("""
                INSERT INTO "DayRatings" ("UserId", "Date", "MoodEncrypted")
                SELECT DISTINCT ON ("UserId", "EntryDate") "UserId", "EntryDate", "MoodEncrypted"
                FROM "Entries"
                WHERE "Precision" = 0 AND "MoodEncrypted" IS NOT NULL
                ORDER BY "UserId", "EntryDate", ("DeletedAt" IS NOT NULL), "CreatedAt";
                """);

            migrationBuilder.DropColumn(
                name: "MoodEncrypted",
                table: "Entries");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "MoodEncrypted",
                table: "Entries",
                type: "text",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE "Entries" e SET "MoodEncrypted" = r."MoodEncrypted"
                FROM "DayRatings" r
                WHERE e."UserId" = r."UserId" AND e."EntryDate" = r."Date" AND e."Precision" = 0;
                """);

            migrationBuilder.DropTable(
                name: "DayRatings");

            migrationBuilder.CreateIndex(
                name: "IX_Entries_UserId_Day",
                table: "Entries",
                columns: new[] { "UserId", "EntryDate" },
                unique: true,
                filter: "\"Precision\" = 0 AND \"DeletedAt\" IS NULL");
        }
    }
}
