using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Expense.Tracking.Reporting.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TaxMappings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "tax_mappings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "char(36)", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "char(36)", nullable: false),
                    category = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: false),
                    category_key = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: false),
                    kind = table.Column<string>(type: "varchar(24)", maxLength: 24, nullable: false),
                    code = table.Column<string>(type: "varchar(4)", maxLength: 4, nullable: true),
                    party_name = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: true),
                    party_tax_id = table.Column<string>(type: "varchar(14)", maxLength: 14, nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "datetime", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "datetime", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tax_mappings", x => x.id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_tax_mappings_owner_user_id_category_key",
                table: "tax_mappings",
                columns: new[] { "owner_user_id", "category_key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "tax_mappings");
        }
    }
}
