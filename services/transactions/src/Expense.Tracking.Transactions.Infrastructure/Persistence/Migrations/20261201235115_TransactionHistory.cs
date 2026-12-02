using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Expense.Tracking.Transactions.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TransactionHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "transaction_history",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    transaction_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    transaction_version = table.Column<int>(type: "int", nullable: false),
                    kind = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false),
                    source = table.Column<string>(type: "varchar(24)", maxLength: 24, nullable: false),
                    source_detail = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    changed_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    changes = table.Column<string>(type: "text", nullable: false),
                    snapshot = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_transaction_history", x => x.id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_transaction_history_owner_user_id_kind_changed_at_utc",
                table: "transaction_history",
                columns: new[] { "owner_user_id", "kind", "changed_at_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_transaction_history_transaction_id_owner_user_id",
                table: "transaction_history",
                columns: new[] { "transaction_id", "owner_user_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "transaction_history");
        }
    }
}
