using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Organizations;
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
        // P3 · ORC-229: organización obligatoria; el valor por defecto rellena las filas existentes en P3SchemaUpdate.
        b.Property(x => x.OrganizationId).HasDefaultValue(OrganizationDefaults.DefaultOrganizationGuid);
        b.HasIndex(x => x.OrganizationId);
        b.HasOne(x => x.Organization).WithMany(o => o.Sites).HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.ResponsiblePerson).HasMaxLength(ResponsiblePersonResolver.MaxLength);
        // ORC-236: categoría opcional (nula en los locales existentes); migración UxSiteCategory.
        b.Property(x => x.Category).HasMaxLength(RackPulse.Contracts.Catalogs.SiteCategoryCatalog.MaxLength).IsRequired(false);
        // ORC-251: pin del mapa opcional; migración SiteLocationOptional (los locales existentes quedan en true).
        // ValueGeneratedNever: sin él EF omitiría el INSERT de false y la BD aplicaría el valor por defecto (true).
        b.Property(x => x.HasLocation).HasDefaultValue(true).ValueGeneratedNever();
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
        b.Property(x => x.FloorPlanImagePath).HasMaxLength(1024);
        b.Property(x => x.FloorPlanSourceFileName).HasMaxLength(260);
        b.Property(x => x.FloorPlanMediaType).HasMaxLength(128);
        b.Property(x => x.ResponsiblePerson).HasMaxLength(ResponsiblePersonResolver.MaxLength);
        b.Property(x => x.Code).HasMaxLength(32);
        b.Property(x => x.Notes).HasMaxLength(4000);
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
        b.Property(x => x.ShapeKind).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.ResponsiblePerson).HasMaxLength(ResponsiblePersonResolver.MaxLength);
        b.Property(x => x.Code).IsRequired().HasMaxLength(32).HasDefaultValue(string.Empty);
        b.Property(x => x.Notes).IsRequired().HasMaxLength(1000).HasDefaultValue(string.Empty);
        b.HasIndex(x => new { x.FloorId, x.Name }).IsUnique();
        // Como mucho una sala DEFAULT por planta.
        b.HasIndex(x => x.FloorId).IsUnique().HasFilter("\"IsDefault\" = 1").HasDatabaseName("IX_Rooms_FloorId_Default");
        b.HasOne(x => x.Floor).WithMany(f => f.Rooms).HasForeignKey(x => x.FloorId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class FurnitureConfiguration : IEntityTypeConfiguration<FurnitureEntity>
{
    public void Configure(EntityTypeBuilder<FurnitureEntity> b)
    {
        b.ToTable("FloorFurniture");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.Label).IsRequired().HasMaxLength(128).HasDefaultValue(string.Empty);
        b.HasIndex(x => x.FloorId);
        b.HasIndex(x => x.RoomId);
        b.HasIndex(x => new { x.FloorId, x.ZOrder });
        b.HasOne(x => x.Floor).WithMany().HasForeignKey(x => x.FloorId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Room).WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class FloorPlanWallConfiguration : IEntityTypeConfiguration<FloorPlanWallEntity>
{
    public void Configure(EntityTypeBuilder<FloorPlanWallEntity> b)
    {
        b.ToTable("FloorPlanWalls");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Label).IsRequired().HasMaxLength(128).HasDefaultValue(string.Empty);
        b.HasIndex(x => x.FloorId);
        b.HasIndex(x => new { x.FloorId, x.SortOrder });
        b.HasOne(x => x.Floor).WithMany().HasForeignKey(x => x.FloorId).OnDelete(DeleteBehavior.Cascade);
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
