using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Khyout.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddRfqConcurrencyVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Version",
                table: "rfq_requests",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "Version",
                table: "rfq_quotations",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Version",
                table: "rfq_requests");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "rfq_quotations");
        }
    }
}
