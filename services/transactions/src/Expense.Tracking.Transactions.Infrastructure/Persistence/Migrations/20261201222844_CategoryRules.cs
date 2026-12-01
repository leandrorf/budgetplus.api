using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Expense.Tracking.Transactions.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CategoryRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "category_rule_id",
                table: "import_lines",
                type: "char(36)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "category_rule_pattern",
                table: "import_lines",
                type: "varchar(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "category_rules",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    pattern = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: false),
                    pattern_key = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: false),
                    category = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: false),
                    type = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: true),
                    account_id = table.Column<Guid>(type: "char(36)", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_category_rules", x => x.id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_category_rules_owner_user_id",
                table: "category_rules",
                column: "owner_user_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "category_rules");

            migrationBuilder.DropColumn(
                name: "category_rule_id",
                table: "import_lines");

            migrationBuilder.DropColumn(
                name: "category_rule_pattern",
                table: "import_lines");
        }
    }
}
