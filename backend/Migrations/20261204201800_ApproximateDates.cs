using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Journal.Migrations
{
    /// <inheritdoc />
    public partial class ApproximateDates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Entries_UserId_EntryDate",
                table: "Entries");

            migrationBuilder.AddColumn<DateOnly>(
                name: "PeriodEnd",
                table: "Entries",
                type: "date",
                nullable: false,
                defaultValue: new DateOnly(1, 1, 1));

            migrationBuilder.AddColumn<int>(
                name: "Precision",
                table: "Entries",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "TitleEncrypted",
                table: "Entries",
                type: "text",
                nullable: false,
                defaultValue: "");

            // Existing entries are all days: each ends on its own date.
            migrationBuilder.Sql("UPDATE \"Entries\" SET \"PeriodEnd\" = \"EntryDate\";");

            migrationBuilder.CreateIndex(
                name: "IX_Entries_UserId_Day",
                table: "Entries",
                columns: new[] { "UserId", "EntryDate" },
                unique: true,
                filter: "\"Precision\" = 0");

            migrationBuilder.CreateIndex(
                name: "IX_Entries_UserId_EntryDate_Precision",
                table: "Entries",
                columns: new[] { "UserId", "EntryDate", "Precision" });

            migrationBuilder.CreateIndex(
                name: "IX_Entries_UserId_PeriodEnd",
                table: "Entries",
                columns: new[] { "UserId", "PeriodEnd" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Month and year entries can't be represented without these columns: refuse rather than lose them.
            migrationBuilder.Sql("DO $$ BEGIN IF EXISTS (SELECT 1 FROM \"Entries\" WHERE \"Precision\" <> 0) THEN RAISE EXCEPTION 'Month and year entries exist; export them before downgrading.'; END IF; END $$;");

            migrationBuilder.DropIndex(
                name: "IX_Entries_UserId_Day",
                table: "Entries");

            migrationBuilder.DropIndex(
                name: "IX_Entries_UserId_EntryDate_Precision",
                table: "Entries");

            migrationBuilder.DropIndex(
                name: "IX_Entries_UserId_PeriodEnd",
                table: "Entries");

            migrationBuilder.DropColumn(
                name: "PeriodEnd",
                table: "Entries");

            migrationBuilder.DropColumn(
                name: "Precision",
                table: "Entries");

            migrationBuilder.DropColumn(
                name: "TitleEncrypted",
                table: "Entries");

            migrationBuilder.CreateIndex(
                name: "IX_Entries_UserId_EntryDate",
                table: "Entries",
                columns: new[] { "UserId", "EntryDate" },
                unique: true);
        }
    }
}
