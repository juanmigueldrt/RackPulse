using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RackPulse.Data.Entities;

namespace RackPulse.Data.Configurations;

internal sealed class RackConfiguration : IEntityTypeConfiguration<RackEntity>
{
    public void Configure(EntityTypeBuilder<RackEntity> b)
    {
        b.ToTable("Racks", t =>
        {
            t.HasCheckConstraint("CK_Racks_HeightU", "\"HeightU\" > 0");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Name).IsRequired().HasMaxLength(128);
        b.Property(x => x.Location).IsRequired().HasMaxLength(256);
        b.HasIndex(x => x.Name).IsUnique();
        b.HasIndex(x => x.FloorId);
        b.HasIndex(x => x.RoomId);
        b.HasIndex(x => x.OrganizationId); // P3 · ORC-229 (sin FK, como RoomId)
        b.HasOne(x => x.Floor).WithMany().HasForeignKey(x => x.FloorId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class DeviceConfiguration : IEntityTypeConfiguration<DeviceEntity>
{
    public void Configure(EntityTypeBuilder<DeviceEntity> b)
    {
        b.ToTable("Devices", t =>
        {
            t.HasCheckConstraint("CK_Devices_PositionU", "\"PositionU\" >= 1");
            t.HasCheckConstraint("CK_Devices_HeightU", "\"HeightU\" >= 1");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Name).IsRequired().HasMaxLength(128);
        b.Property(x => x.Model).IsRequired().HasMaxLength(256);
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.Manufacturer).IsRequired().HasMaxLength(128);
        b.Property(x => x.SerialNumber).HasMaxLength(128);
        b.Property(x => x.ResponsiblePerson).HasMaxLength(RackPulse.Contracts.Hierarchy.ResponsiblePersonResolver.MaxLength);
        b.Property(x => x.ManagementIp).HasMaxLength(45);
        b.HasIndex(x => new { x.RackId, x.Name }).IsUnique();
        b.HasIndex(x => x.TemplateId);
        b.HasOne<SnmpProfileEntity>().WithMany().HasForeignKey(x => x.SnmpProfileId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne(x => x.Rack).WithMany(r => r.Devices).HasForeignKey(x => x.RackId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Template).WithMany().HasForeignKey(x => x.TemplateId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class PortConfiguration : IEntityTypeConfiguration<PortEntity>
{
    public void Configure(EntityTypeBuilder<PortEntity> b)
    {
        b.ToTable("Ports", t =>
        {
            t.HasCheckConstraint("CK_Ports_Number", "\"Number\" >= 1");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Face).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Medium).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.State).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Label).HasMaxLength(64);
        b.Property(x => x.SpeedLabel).HasMaxLength(32);
        b.Property(x => x.VlanLabel).HasMaxLength(32);
        b.HasIndex(x => new { x.DeviceId, x.Face, x.Number }).IsUnique();
        b.HasOne(x => x.Device).WithMany(d => d.Ports).HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class OutletConfiguration : IEntityTypeConfiguration<OutletEntity>
{
    public void Configure(EntityTypeBuilder<OutletEntity> b)
    {
        b.ToTable("Outlets");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Code).IsRequired().HasMaxLength(32);
        b.Property(x => x.Location).IsRequired().HasMaxLength(256);
        b.Property(x => x.Label).HasMaxLength(128);
        b.Property(x => x.Workstation).HasMaxLength(128);
        // Los códigos del mock (R-1xx, RP-ii-pp) son únicos en toda la organización.
        b.HasIndex(x => x.Code).IsUnique();
        b.HasIndex(x => x.FloorId);
        b.HasIndex(x => x.RoomId);
        b.HasOne(x => x.Floor).WithMany().HasForeignKey(x => x.FloorId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne(x => x.Room).WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class EndpointConfiguration : IEntityTypeConfiguration<EndpointEntity>
{
    public void Configure(EntityTypeBuilder<EndpointEntity> b)
    {
        b.ToTable("Endpoints");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Name).IsRequired().HasMaxLength(128);
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.Ip).HasMaxLength(64);
        b.Property(x => x.Mac).HasMaxLength(32);
        b.Property(x => x.AssignedTo).HasMaxLength(128);
        b.Property(x => x.Status).HasMaxLength(32);
        b.Property(x => x.Vendor).HasMaxLength(128);
        b.HasIndex(x => x.Name).IsUnique();
    }
}

internal sealed class ConnectionConfiguration : IEntityTypeConfiguration<ConnectionEntity>
{
    public void Configure(EntityTypeBuilder<ConnectionEntity> b)
    {
        b.ToTable("Connections", t =>
        {
            t.HasCheckConstraint(
                "CK_Connections_Endpoints",
                "(\"Kind\" = 'PatchCable' AND \"FromPortId\" IS NOT NULL AND \"ToPortId\" IS NOT NULL) OR " +
                "(\"Kind\" = 'StructuredCabling' AND \"FromPortId\" IS NOT NULL AND \"ToOutletId\" IS NOT NULL) OR " +
                "(\"Kind\" = 'UserDrop' AND \"FromOutletId\" IS NOT NULL AND \"ToEndpointId\" IS NOT NULL)");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Face).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Category).HasMaxLength(32);
        b.Property(x => x.Color).HasMaxLength(32);
        b.Property(x => x.Label).HasMaxLength(128);

        // Cada extremo físico admite un único cable (SQLite trata los NULL como distintos en índices únicos).
        b.HasIndex(x => x.FromPortId).IsUnique();
        b.HasIndex(x => x.ToPortId).IsUnique();
        b.HasIndex(x => x.FromOutletId).IsUnique();
        b.HasIndex(x => x.ToOutletId).IsUnique();
        b.HasIndex(x => x.ToEndpointId).IsUnique();
        b.HasIndex(x => x.Kind);

        // Si desaparece un extremo, desaparece el cable (sin ciclos: los puertos, rosetas y equipos finales no apuntan a conexiones).
        b.HasOne(x => x.FromPort).WithMany().HasForeignKey(x => x.FromPortId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.ToPort).WithMany().HasForeignKey(x => x.ToPortId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.FromOutlet).WithMany().HasForeignKey(x => x.FromOutletId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.ToOutlet).WithMany().HasForeignKey(x => x.ToOutletId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.ToEndpoint).WithMany().HasForeignKey(x => x.ToEndpointId).OnDelete(DeleteBehavior.Cascade);
    }
}
