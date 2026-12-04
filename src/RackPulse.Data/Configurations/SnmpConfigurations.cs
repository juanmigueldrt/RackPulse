using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RackPulse.Data.Entities;

namespace RackPulse.Data.Configurations;

internal sealed class SnmpProfileConfiguration : IEntityTypeConfiguration<SnmpProfileEntity>
{
    public void Configure(EntityTypeBuilder<SnmpProfileEntity> b)
    {
        b.ToTable("SnmpProfiles");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Name).IsRequired().HasMaxLength(100);
        b.Property(x => x.CommunityProtected).IsRequired();
        b.HasIndex(x => new { x.OrganizationId, x.Name });
        b.HasOne<OrganizationEntity>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
    }
}
