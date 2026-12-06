using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Journal.Migrations
{
    /// <inheritdoc />
    public partial class JournalSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Private",
                table: "Tags",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "ReminderDays",
                table: "Tags",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ReminderSentOn",
                table: "Tags",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ReminderSince",
                table: "Tags",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DefaultJournalId",
                table: "AspNetUsers",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ReminderDaily",
                table: "AspNetUsers",
                type: "boolean",
                nullable: false,
                defaultValue: true);   // people with reminders on keep getting the daily one

            migrationBuilder.CreateTable(
                name: "PrivateUnlocks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<string>(type: "text", nullable: false),
                    FamilyId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PrivateUnlocks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PrivateUnlocks_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PrivateUnlocks_UserId_FamilyId",
                table: "PrivateUnlocks",
                columns: new[] { "UserId", "FamilyId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PrivateUnlocks");

            migrationBuilder.DropColumn(
                name: "Private",
                table: "Tags");

            migrationBuilder.DropColumn(
                name: "ReminderDays",
                table: "Tags");

            migrationBuilder.DropColumn(
                name: "ReminderSentOn",
                table: "Tags");

            migrationBuilder.DropColumn(
                name: "ReminderSince",
                table: "Tags");

            migrationBuilder.DropColumn(
                name: "DefaultJournalId",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "ReminderDaily",
                table: "AspNetUsers");
        }
    }
}
