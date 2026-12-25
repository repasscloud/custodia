using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Custodia.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class ImportFiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // True for existing imports, because their spreadsheets were kept until now or may have been left behind.
            migrationBuilder.AddColumn<bool>(
                name: "HasFile",
                table: "ImportJobs",
                type: "bit",
                nullable: false,
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "HasFile",
                table: "ImportJobs");
        }
    }
}
