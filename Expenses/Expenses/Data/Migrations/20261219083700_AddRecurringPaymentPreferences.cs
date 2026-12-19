using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Expenses.Migrations
{
    /// <inheritdoc />
    public partial class AddRecurringPaymentPreferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RecurringPaymentPreferences",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserId = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    CategoryRuleId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecurringPaymentPreferences", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RecurringPaymentPreferences_CategoryRules_CategoryRuleId",
                        column: x => x.CategoryRuleId,
                        principalTable: "CategoryRules",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RecurringPaymentPreferences_CategoryRuleId",
                table: "RecurringPaymentPreferences",
                column: "CategoryRuleId");

            migrationBuilder.CreateIndex(
                name: "IX_RecurringPaymentPreferences_UserId_CategoryRuleId",
                table: "RecurringPaymentPreferences",
                columns: new[] { "UserId", "CategoryRuleId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RecurringPaymentPreferences");
        }
    }
}
