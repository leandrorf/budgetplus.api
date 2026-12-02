using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Expense.Tracking.Transactions.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CatalogCategoriesAndPeople : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "person_id",
                table: "transactions",
                type: "char(36)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "subcategory",
                table: "transactions",
                type: "varchar(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "person_id",
                table: "recurrences",
                type: "char(36)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "subcategory",
                table: "recurrences",
                type: "varchar(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "catalog_categories",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    name = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: false),
                    name_key = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: false),
                    parent_id = table.Column<Guid>(type: "char(36)", nullable: true),
                    is_archived = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_catalog_categories", x => x.id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "people",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    name = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: false),
                    name_key = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: false),
                    is_archived = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_people", x => x.id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_catalog_categories_owner_user_id",
                table: "catalog_categories",
                column: "owner_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_people_owner_user_id_name_key",
                table: "people",
                columns: new[] { "owner_user_id", "name_key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "catalog_categories");

            migrationBuilder.DropTable(
                name: "people");

            migrationBuilder.DropColumn(
                name: "person_id",
                table: "transactions");

            migrationBuilder.DropColumn(
                name: "subcategory",
                table: "transactions");

            migrationBuilder.DropColumn(
                name: "person_id",
                table: "recurrences");

            migrationBuilder.DropColumn(
                name: "subcategory",
                table: "recurrences");
        }
    }
}
