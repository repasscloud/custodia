using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Custodia.Migrations.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class MainPhoto : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsMain",
                table: "Attachments",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsMain",
                table: "Attachments");
        }
    }
}
