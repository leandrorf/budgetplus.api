using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Expense.Tracking.Transactions.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ImportTransfers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "import_batch_id",
                table: "transfers",
                type: "char(36)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "matched_transfer_id",
                table: "import_lines",
                type: "char(36)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "transfer",
                table: "import_lines",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "transfer_account_id",
                table: "import_lines",
                type: "char(36)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "transfer_id",
                table: "import_lines",
                type: "char(36)",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_transfers_import_batch_id",
                table: "transfers",
                column: "import_batch_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_transfers_import_batch_id",
                table: "transfers");

            migrationBuilder.DropColumn(
                name: "import_batch_id",
                table: "transfers");

            migrationBuilder.DropColumn(
                name: "matched_transfer_id",
                table: "import_lines");

            migrationBuilder.DropColumn(
                name: "transfer",
                table: "import_lines");

            migrationBuilder.DropColumn(
                name: "transfer_account_id",
                table: "import_lines");

            migrationBuilder.DropColumn(
                name: "transfer_id",
                table: "import_lines");
        }
    }
}
