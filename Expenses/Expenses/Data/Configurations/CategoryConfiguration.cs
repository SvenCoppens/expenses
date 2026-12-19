using Expenses.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Expenses.Data.Configurations;

public class CategoryConfiguration : IEntityTypeConfiguration<Category>
{
    public const int MaxNameLength = 100;
    public const int MaxIconLength = 50;

    public void Configure(EntityTypeBuilder<Category> builder)
    {
        builder.ToTable("Categories");
        builder.HasKey(c => c.Id);

        builder.Property(c => c.UserId)
            .IsRequired()
            .HasMaxLength(450);

        builder.Property(c => c.Name)
            .IsRequired()
            .HasMaxLength(MaxNameLength);

        builder.Property(c => c.ColorCode)
            .HasMaxLength(7);

        builder.Property(c => c.Icon)
            .HasMaxLength(MaxIconLength);

        builder.HasIndex(c => c.UserId);

        builder.HasOne(c => c.ParentCategory)
            .WithMany(c => c.Subcategories)
            .HasForeignKey(c => c.ParentCategoryId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
