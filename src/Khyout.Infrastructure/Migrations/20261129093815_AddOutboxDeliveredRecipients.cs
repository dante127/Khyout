using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Khyout.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddOutboxDeliveredRecipients : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "delivered_recipients",
                table: "outbox_messages",
                type: "jsonb",
                nullable: false,
                defaultValue: "[]");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "delivered_recipients",
                table: "outbox_messages");
        }
    }
}
