using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Journal.Migrations
{
    /// <inheritdoc />
    public partial class StarsMoodsAndSavedSearches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "MoodEncrypted",
                table: "Entries",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Starred",
                table: "Entries",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "MoodEnabled",
                table: "AspNetUsers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "SavedSearchesEncrypted",
                table: "AspNetUsers",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MoodEncrypted",
                table: "Entries");

            migrationBuilder.DropColumn(
                name: "Starred",
                table: "Entries");

            migrationBuilder.DropColumn(
                name: "MoodEnabled",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "SavedSearchesEncrypted",
                table: "AspNetUsers");
        }
    }
}
