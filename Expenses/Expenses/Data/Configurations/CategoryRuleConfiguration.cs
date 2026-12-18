using System.Text.Json;
using System.Text.Json.Serialization;
using Expenses.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Expenses.Data.Configurations;

public class CategoryRuleConfiguration : IEntityTypeConfiguration<CategoryRule>
{
    /// <summary>
    /// JSON shape of the Conditions column: camelCase properties, enums by name, e.g.
    /// <c>[{"field":"Description","matchType":"Contains","pattern":"Bcmc","isExclude":false}]</c>.
    /// The migration that introduced the column writes this same shape.
    /// </summary>
    internal static readonly JsonSerializerOptions ConditionsJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public void Configure(EntityTypeBuilder<CategoryRule> builder)
    {
        builder.ToTable("CategoryRules");
        builder.HasKey(r => r.Id);

        builder.Property(r => r.UserId)
            .IsRequired()
            .HasMaxLength(450);

        builder.Property(r => r.Name)
            .IsRequired()
            .HasMaxLength(150);

        // Conditions are stored as one JSON array: nothing queries single conditions in SQL.
        builder.Property(r => r.Conditions)
            .IsRequired()
            .HasConversion(
                conditions => JsonSerializer.Serialize(conditions, ConditionsJsonOptions),
                json => JsonSerializer.Deserialize<List<RuleCondition>>(json, ConditionsJsonOptions) ?? new List<RuleCondition>(),
                new ValueComparer<List<RuleCondition>>(
                    (a, b) => a!.SequenceEqual(b!),
                    conditions => conditions.Aggregate(0, (hash, c) => HashCode.Combine(hash, c.GetHashCode())),
                    conditions => conditions.ToList()));

        builder.Property(r => r.MinAmount)
            .HasPrecision(18, 2);

        builder.Property(r => r.MaxAmount)
            .HasPrecision(18, 2);

        builder.HasIndex(r => new { r.UserId, r.Priority });

        builder.HasOne(r => r.Category)
            .WithMany()
            .HasForeignKey(r => r.CategoryId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(r => r.Subcategory)
            .WithMany()
            .HasForeignKey(r => r.SubcategoryId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
