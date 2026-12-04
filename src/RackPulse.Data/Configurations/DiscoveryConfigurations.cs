using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RackPulse.Data.Entities;

namespace RackPulse.Data.Configurations;

internal sealed class DiscoveryScanRunConfiguration : IEntityTypeConfiguration<DiscoveryScanRunEntity>
{
    public void Configure(EntityTypeBuilder<DiscoveryScanRunEntity> b)
    {
        b.ToTable("DiscoveryScanRuns");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Target).IsRequired().HasMaxLength(64);
        b.Property(x => x.ErrorMessage).HasMaxLength(512);
        b.Property(x => x.StartedBy).IsRequired().HasMaxLength(128);
        b.HasIndex(x => new { x.OrganizationId, x.StartedAt });
        b.HasOne<OrganizationEntity>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<NetworkEntity>().WithMany().HasForeignKey(x => x.NetworkId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class DiscoveryProposalConfiguration : IEntityTypeConfiguration<DiscoveryProposalEntity>
{
    public void Configure(EntityTypeBuilder<DiscoveryProposalEntity> b)
    {
        b.ToTable("DiscoveryProposals");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Fingerprint).IsRequired().HasMaxLength(128);
        b.Property(x => x.Ip).HasMaxLength(45);
        b.Property(x => x.Mac).HasMaxLength(17);
        b.Property(x => x.Vendor).HasMaxLength(128);
        b.Property(x => x.Detail).HasMaxLength(512);
        b.Property(x => x.ResolvedBy).HasMaxLength(128);
        b.HasIndex(x => new { x.OrganizationId, x.Status });
        b.HasIndex(x => new { x.OrganizationId, x.Fingerprint }).IsUnique().HasFilter("\"Status\" = 0");
        b.HasOne(x => x.ScanRun).WithMany().HasForeignKey(x => x.ScanRunId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<NetworkEntity>().WithMany().HasForeignKey(x => x.NetworkId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne<EndpointEntity>().WithMany().HasForeignKey(x => x.TargetEndpointId).OnDelete(DeleteBehavior.SetNull);
    }
}
