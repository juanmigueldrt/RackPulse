using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RackPulse.Data.Entities;

namespace RackPulse.Data.Configurations;

internal sealed class SiteConfiguration : IEntityTypeConfiguration<SiteEntity>
{
    public void Configure(EntityTypeBuilder<SiteEntity> b)
    {
        b.ToTable("Sites");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Name).IsRequired().HasMaxLength(128);
        b.Property(x => x.Address).IsRequired().HasMaxLength(256);
        b.Property(x => x.City).IsRequired().HasMaxLength(128);
        b.Property(x => x.Status).IsRequired().HasMaxLength(64);
        b.HasIndex(x => x.Name).IsUnique();
    }
}

internal sealed class FloorConfiguration : IEntityTypeConfiguration<FloorEntity>
{
    public void Configure(EntityTypeBuilder<FloorEntity> b)
    {
        b.ToTable("Floors");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Name).IsRequired().HasMaxLength(128);
        b.HasIndex(x => new { x.SiteId, x.Level }).IsUnique();
        b.HasOne(x => x.Site).WithMany(s => s.Floors).HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RoomConfiguration : IEntityTypeConfiguration<RoomEntity>
{
    public void Configure(EntityTypeBuilder<RoomEntity> b)
    {
        b.ToTable("Rooms");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Name).IsRequired().HasMaxLength(128);
        b.Property(x => x.Category).IsRequired().HasMaxLength(64);
        b.Property(x => x.Outline).HasJsonListConversion().HasColumnName("OutlineJson");
        b.HasIndex(x => new { x.FloorId, x.Name }).IsUnique();
        b.HasOne(x => x.Floor).WithMany(f => f.Rooms).HasForeignKey(x => x.FloorId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class CableRunConfiguration : IEntityTypeConfiguration<CableRunEntity>
{
    public void Configure(EntityTypeBuilder<CableRunEntity> b)
    {
        b.ToTable("CableRuns");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Vertices).HasJsonListConversion().HasColumnName("VerticesJson");
        b.Property(x => x.FirstBend).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.Label).IsRequired().HasMaxLength(128);
        b.Property(x => x.Category).IsRequired().HasMaxLength(32);
        b.Property(x => x.ColorTokenKey).HasMaxLength(64);
        b.HasIndex(x => x.FloorId);
        b.HasIndex(x => x.FromPortId);
        b.HasIndex(x => x.ToOutletId);
        b.HasOne(x => x.Floor).WithMany().HasForeignKey(x => x.FloorId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.FromPort).WithMany().HasForeignKey(x => x.FromPortId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne(x => x.ToOutlet).WithMany().HasForeignKey(x => x.ToOutletId).OnDelete(DeleteBehavior.SetNull);
    }
}
