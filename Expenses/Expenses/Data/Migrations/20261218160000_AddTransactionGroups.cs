using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Expenses.Migrations
{
    /// <inheritdoc />
    public partial class AddTransactionGroups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TransactionGroups",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserId = table.Column<string>(type: "TEXT", maxLength: 450, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, collation: "NOCASE"),
                    CategoryId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SubcategoryId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Notes = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TransactionGroups", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TransactionGroups_Categories_CategoryId",
                        column: x => x.CategoryId,
                        principalTable: "Categories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_TransactionGroups_Categories_SubcategoryId",
                        column: x => x.SubcategoryId,
                        principalTable: "Categories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.AddColumn<Guid>(
                name: "TransactionGroupId",
                table: "Transactions",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "MarkAsRefund",
                table: "CategoryRules",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_Transactions_TransactionGroupId",
                table: "Transactions",
                column: "TransactionGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_TransactionGroups_CategoryId",
                table: "TransactionGroups",
                column: "CategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_TransactionGroups_SubcategoryId",
                table: "TransactionGroups",
                column: "SubcategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_TransactionGroups_UserId_Name",
                table: "TransactionGroups",
                columns: new[] { "UserId", "Name" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Transactions_TransactionGroups_TransactionGroupId",
                table: "Transactions",
                column: "TransactionGroupId",
                principalTable: "TransactionGroups",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Transactions_TransactionGroups_TransactionGroupId",
                table: "Transactions");

            migrationBuilder.DropTable(
                name: "TransactionGroups");

            migrationBuilder.DropIndex(
                name: "IX_Transactions_TransactionGroupId",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "TransactionGroupId",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "MarkAsRefund",
                table: "CategoryRules");
        }
    }
}
