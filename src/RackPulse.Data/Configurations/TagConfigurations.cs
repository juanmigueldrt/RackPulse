using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RackPulse.Data.Entities;

namespace RackPulse.Data.Configurations;

internal sealed class TagConfiguration : IEntityTypeConfiguration<TagEntity>
{
    public void Configure(EntityTypeBuilder<TagEntity> b)
    {
        b.ToTable("Tags");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Name).IsRequired().HasMaxLength(48);
        b.Property(x => x.NormalizedName).IsRequired().HasMaxLength(48);
        b.Property(x => x.ColorTokenKey).IsRequired().HasMaxLength(64);
        b.HasIndex(x => new { x.OrganizationId, x.NormalizedName }).IsUnique();
        b.HasOne<OrganizationEntity>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class DeviceTagConfiguration : IEntityTypeConfiguration<DeviceTagEntity>
{
    public void Configure(EntityTypeBuilder<DeviceTagEntity> b)
    {
        b.ToTable("DeviceTags");
        b.HasKey(x => new { x.TagId, x.DeviceId });
        b.HasIndex(x => x.DeviceId);
        b.HasOne<TagEntity>().WithMany().HasForeignKey(x => x.TagId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<DeviceEntity>().WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class SiteTagConfiguration : IEntityTypeConfiguration<SiteTagEntity>
{
    public void Configure(EntityTypeBuilder<SiteTagEntity> b)
    {
        b.ToTable("SiteTags");
        b.HasKey(x => new { x.TagId, x.SiteId });
        b.HasIndex(x => x.SiteId);
        b.HasOne<TagEntity>().WithMany().HasForeignKey(x => x.TagId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<SiteEntity>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class NetworkTagConfiguration : IEntityTypeConfiguration<NetworkTagEntity>
{
    public void Configure(EntityTypeBuilder<NetworkTagEntity> b)
    {
        b.ToTable("NetworkTags");
        b.HasKey(x => new { x.TagId, x.NetworkId });
        b.HasIndex(x => x.NetworkId);
        b.HasOne<TagEntity>().WithMany().HasForeignKey(x => x.TagId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<NetworkEntity>().WithMany().HasForeignKey(x => x.NetworkId).OnDelete(DeleteBehavior.Cascade);
    }
}
