using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Expense.Tracking.Reporting.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BudgetAlerts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "budget_alert_keys",
                table: "reminder_settings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "budget_alert_month",
                table: "reminder_settings",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "budget_alerts",
                table: "reminder_settings",
                type: "varchar(24)",
                maxLength: 24,
                nullable: false,
                defaultValue: "Exceeded");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "budget_alert_keys",
                table: "reminder_settings");

            migrationBuilder.DropColumn(
                name: "budget_alert_month",
                table: "reminder_settings");

            migrationBuilder.DropColumn(
                name: "budget_alerts",
                table: "reminder_settings");
        }
    }
}
