using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Expense.Tracking.Transactions.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TransferExternalIds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "from_external_id",
                table: "transfers",
                type: "varchar(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "to_external_id",
                table: "transfers",
                type: "varchar(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_transfers_owner_user_id_from_account_id_from_external_id",
                table: "transfers",
                columns: new[] { "owner_user_id", "from_account_id", "from_external_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_transfers_owner_user_id_to_account_id_to_external_id",
                table: "transfers",
                columns: new[] { "owner_user_id", "to_account_id", "to_external_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_transfers_owner_user_id_from_account_id_from_external_id",
                table: "transfers");

            migrationBuilder.DropIndex(
                name: "IX_transfers_owner_user_id_to_account_id_to_external_id",
                table: "transfers");

            migrationBuilder.DropColumn(
                name: "from_external_id",
                table: "transfers");

            migrationBuilder.DropColumn(
                name: "to_external_id",
                table: "transfers");
        }
    }
}
