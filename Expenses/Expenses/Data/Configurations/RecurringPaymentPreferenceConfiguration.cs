using Expenses.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Expenses.Data.Configurations;

public class RecurringPaymentPreferenceConfiguration : IEntityTypeConfiguration<RecurringPaymentPreference>
{
    public void Configure(EntityTypeBuilder<RecurringPaymentPreference> builder)
    {
        builder.ToTable("RecurringPaymentPreferences");
        builder.HasKey(p => p.Id);

        builder.Property(p => p.UserId)
            .IsRequired()
            .HasMaxLength(450);

        builder.HasIndex(p => new { p.UserId, p.CategoryRuleId })
            .IsUnique();

        // The payee is the rule: deleting the rule drops the verdict about it.
        builder.HasOne(p => p.CategoryRule)
            .WithMany()
            .HasForeignKey(p => p.CategoryRuleId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
