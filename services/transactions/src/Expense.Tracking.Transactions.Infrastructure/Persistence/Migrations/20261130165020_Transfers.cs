using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Expense.Tracking.Transactions.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Transfers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "transfers",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    from_account_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    from_account_scope = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    to_account_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    to_account_scope = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    currency = table.Column<string>(type: "varchar(3)", maxLength: 3, nullable: false),
                    occurred_on = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    description = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: true),
                    notes = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_transfers", x => x.id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_transfers_owner_user_id_from_account_id",
                table: "transfers",
                columns: new[] { "owner_user_id", "from_account_id" });

            migrationBuilder.CreateIndex(
                name: "IX_transfers_owner_user_id_occurred_on",
                table: "transfers",
                columns: new[] { "owner_user_id", "occurred_on" });

            migrationBuilder.CreateIndex(
                name: "IX_transfers_owner_user_id_to_account_id",
                table: "transfers",
                columns: new[] { "owner_user_id", "to_account_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "transfers");
        }
    }
}
