using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Expenses.Migrations
{
    /// <inheritdoc />
    public partial class AddCategoryNecessity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Necessity",
                table: "Categories",
                type: "INTEGER",
                nullable: true);

            // Main categories always carry a value (Discretionary = 0); subcategories stay null (= inherit).
            migrationBuilder.Sql("UPDATE \"Categories\" SET \"Necessity\" = 0 WHERE \"ParentCategoryId\" IS NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Necessity",
                table: "Categories");
        }
    }
}
