using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Journal.Migrations
{
    /// <inheritdoc />
    public partial class Trash : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Entries_UserId_Day",
                table: "Entries");

            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedAt",
                table: "Entries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Entries_UserId_Day",
                table: "Entries",
                columns: new[] { "UserId", "EntryDate" },
                unique: true,
                filter: "\"Precision\" = 0 AND \"DeletedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Entries_UserId_DeletedAt",
                table: "Entries",
                columns: new[] { "UserId", "DeletedAt" },
                filter: "\"DeletedAt\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Entries_UserId_Day",
                table: "Entries");

            migrationBuilder.DropIndex(
                name: "IX_Entries_UserId_DeletedAt",
                table: "Entries");

            migrationBuilder.DropColumn(
                name: "DeletedAt",
                table: "Entries");

            migrationBuilder.CreateIndex(
                name: "IX_Entries_UserId_Day",
                table: "Entries",
                columns: new[] { "UserId", "EntryDate" },
                unique: true,
                filter: "\"Precision\" = 0");
        }
    }
}
