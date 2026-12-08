using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Journal.Migrations
{
    /// <inheritdoc />
    public partial class Blurring : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BlurRejectedEncrypted",
                table: "EntryAiData",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BlurSuggestionEncrypted",
                table: "EntryAiData",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Blurred",
                table: "Entries",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "AiBlurSuggest",
                table: "AspNetUsers",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<int>(
                name: "AiBlurTopics",
                table: "AspNetUsers",
                type: "integer",
                nullable: false,
                defaultValue: 15);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BlurRejectedEncrypted",
                table: "EntryAiData");

            migrationBuilder.DropColumn(
                name: "BlurSuggestionEncrypted",
                table: "EntryAiData");

            migrationBuilder.DropColumn(
                name: "Blurred",
                table: "Entries");

            migrationBuilder.DropColumn(
                name: "AiBlurSuggest",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "AiBlurTopics",
                table: "AspNetUsers");
        }
    }
}
