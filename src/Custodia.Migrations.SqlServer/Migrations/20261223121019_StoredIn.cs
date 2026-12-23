using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Custodia.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class StoredIn : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "StoredIn",
                table: "ImportJobs",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "StoredIn",
                table: "Attachments",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "StoredIn",
                table: "ImportJobs");

            migrationBuilder.DropColumn(
                name: "StoredIn",
                table: "Attachments");
        }
    }
}
