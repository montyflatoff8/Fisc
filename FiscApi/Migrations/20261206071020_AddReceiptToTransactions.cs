using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FiscApi.Migrations
{
    /// <inheritdoc />
    public partial class AddReceiptToTransactions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "HasReceipt",
                table: "Transactions",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ReceiptContentType",
                table: "Transactions",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "HasReceipt",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "ReceiptContentType",
                table: "Transactions");
        }
    }
}
