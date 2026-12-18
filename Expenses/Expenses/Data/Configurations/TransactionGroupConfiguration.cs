using Expenses.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Expenses.Data.Configurations;

public class TransactionGroupConfiguration : IEntityTypeConfiguration<TransactionGroup>
{
    public const int MaxNameLength = 100;
    public const int MaxNotesLength = 1000;

    public void Configure(EntityTypeBuilder<TransactionGroup> builder)
    {
        builder.ToTable("TransactionGroups");
        builder.HasKey(g => g.Id);

        builder.Property(g => g.UserId)
            .IsRequired()
            .HasMaxLength(450);

        // NOCASE so the unique index below treats "Barcelona" and "barcelona" as the same name.
        builder.Property(g => g.Name)
            .IsRequired()
            .HasMaxLength(MaxNameLength)
            .UseCollation("NOCASE");

        builder.Property(g => g.Notes)
            .HasMaxLength(MaxNotesLength);

        builder.HasIndex(g => new { g.UserId, g.Name })
            .IsUnique();

        // Deleting a category clears the override; the group then falls back to its largest expense's category.
        builder.HasOne(g => g.Category)
            .WithMany()
            .HasForeignKey(g => g.CategoryId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne(g => g.Subcategory)
            .WithMany()
            .HasForeignKey(g => g.SubcategoryId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
