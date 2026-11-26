using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Khyout.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSingleAcceptedQuotationPerRfq : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ux_rfq_quotations_one_accepted",
                table: "rfq_quotations",
                column: "rfq_request_id",
                unique: true,
                filter: "status = 'Accepted'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_rfq_quotations_one_accepted",
                table: "rfq_quotations");
        }
    }
}
