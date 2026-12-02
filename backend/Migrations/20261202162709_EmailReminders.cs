using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Journal.Migrations
{
    /// <inheritdoc />
    public partial class EmailReminders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ReminderAttemptAt",
                table: "AspNetUsers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ReminderCheckedFor",
                table: "AspNetUsers",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReminderCodeAttempts",
                table: "AspNetUsers",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ReminderCodeHash",
                table: "AspNetUsers",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReminderCodeSentAt",
                table: "AspNetUsers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReminderEmailEncrypted",
                table: "AspNetUsers",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ReminderEmailVerified",
                table: "AspNetUsers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "ReminderEnabled",
                table: "AspNetUsers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ReminderError",
                table: "AspNetUsers",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReminderHour",
                table: "AspNetUsers",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReminderLastSentAt",
                table: "AspNetUsers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AspNetUsers_ReminderEnabled",
                table: "AspNetUsers",
                column: "ReminderEnabled",
                filter: "\"ReminderEnabled\"");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AspNetUsers_ReminderEnabled",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "ReminderAttemptAt",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "ReminderCheckedFor",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "ReminderCodeAttempts",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "ReminderCodeHash",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "ReminderCodeSentAt",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "ReminderEmailEncrypted",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "ReminderEmailVerified",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "ReminderEnabled",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "ReminderError",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "ReminderHour",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "ReminderLastSentAt",
                table: "AspNetUsers");
        }
    }
}
