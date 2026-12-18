using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Expenses.Migrations
{
    /// <summary>
    /// Replaces MatchField/MatchType/Pattern on CategoryRules with a JSON "Conditions" column. Every existing rule
    /// becomes one include condition with the same field, match type and pattern, so it matches exactly as before.
    /// The JSON shape must match <c>CategoryRuleConfiguration.ConditionsJsonOptions</c>.
    /// </summary>
    public partial class ConvertCategoryRulesToConditions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Conditions",
                table: "CategoryRules",
                type: "TEXT",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.Sql(
                """
                UPDATE "CategoryRules"
                SET "Conditions" = json_array(json_object(
                    'field', CASE "MatchField"
                        WHEN 0 THEN 'Description'
                        WHEN 1 THEN 'Recipient'
                        WHEN 2 THEN 'Notes'
                        WHEN 3 THEN 'AnyText'
                        ELSE 'Description' END,
                    'matchType', CASE "MatchType"
                        WHEN 0 THEN 'Contains'
                        WHEN 1 THEN 'Equals'
                        WHEN 2 THEN 'StartsWith'
                        WHEN 3 THEN 'Regex'
                        ELSE 'Contains' END,
                    'pattern', "Pattern",
                    'isExclude', json('false')));
                """);

            // Plain DROP COLUMN (SQLite 3.35+): the columns have no index or key, so no table rebuild is needed.
            migrationBuilder.Sql("ALTER TABLE \"CategoryRules\" DROP COLUMN \"MatchField\";");
            migrationBuilder.Sql("ALTER TABLE \"CategoryRules\" DROP COLUMN \"MatchType\";");
            migrationBuilder.Sql("ALTER TABLE \"CategoryRules\" DROP COLUMN \"Pattern\";");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MatchField",
                table: "CategoryRules",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "MatchType",
                table: "CategoryRules",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Pattern",
                table: "CategoryRules",
                type: "TEXT",
                maxLength: 500,
                nullable: false,
                defaultValue: "");

            // Only the first include condition survives a downgrade; other and exclude conditions are lost.
            migrationBuilder.Sql(
                """
                UPDATE "CategoryRules"
                SET "MatchField" = CASE (SELECT json_extract(c.value, '$.field') FROM json_each("CategoryRules"."Conditions") c
                                         WHERE json_extract(c.value, '$.isExclude') = 0 ORDER BY c.key LIMIT 1)
                        WHEN 'Recipient' THEN 1 WHEN 'Notes' THEN 2 WHEN 'AnyText' THEN 3 ELSE 0 END,
                    "MatchType" = CASE (SELECT json_extract(c.value, '$.matchType') FROM json_each("CategoryRules"."Conditions") c
                                        WHERE json_extract(c.value, '$.isExclude') = 0 ORDER BY c.key LIMIT 1)
                        WHEN 'Equals' THEN 1 WHEN 'StartsWith' THEN 2 WHEN 'Regex' THEN 3 ELSE 0 END,
                    "Pattern" = COALESCE((SELECT json_extract(c.value, '$.pattern') FROM json_each("CategoryRules"."Conditions") c
                                          WHERE json_extract(c.value, '$.isExclude') = 0 ORDER BY c.key LIMIT 1), '');
                """);

            migrationBuilder.Sql("ALTER TABLE \"CategoryRules\" DROP COLUMN \"Conditions\";");
        }
    }
}
