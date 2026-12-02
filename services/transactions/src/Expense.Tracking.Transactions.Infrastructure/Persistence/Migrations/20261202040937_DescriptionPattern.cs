using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Expense.Tracking.Transactions.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DescriptionPattern : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "description_pattern",
                table: "transactions",
                type: "varchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_transactions_owner_user_id_description_pattern",
                table: "transactions",
                columns: new[] { "owner_user_id", "description_pattern" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_transactions_owner_user_id_description_pattern",
                table: "transactions");

            migrationBuilder.DropColumn(
                name: "description_pattern",
                table: "transactions");
        }
    }
}
