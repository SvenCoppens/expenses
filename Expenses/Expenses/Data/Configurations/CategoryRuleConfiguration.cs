using Expenses.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Expenses.Data.Configurations;

public class CategoryRuleConfiguration : IEntityTypeConfiguration<CategoryRule>
{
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

        builder.Property(r => r.Pattern)
            .IsRequired()
            .HasMaxLength(500);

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
            .OnDelete(DeleteBehavior.NoAction);
    }
}
