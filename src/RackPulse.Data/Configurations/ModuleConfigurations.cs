using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RackPulse.Data.Entities;

namespace RackPulse.Data.Configurations;

// ------------------------------------------------------------------ redes

internal sealed class NetworkConfiguration : IEntityTypeConfiguration<NetworkEntity>
{
    public void Configure(EntityTypeBuilder<NetworkEntity> b)
    {
        b.ToTable("Networks", t =>
        {
            t.HasCheckConstraint("CK_Networks_VlanTag", "\"VlanTag\" IS NULL OR (\"VlanTag\" BETWEEN 1 AND 4094)");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Name).IsRequired().HasMaxLength(128);
        b.Property(x => x.Cidr).IsRequired().HasMaxLength(64);
        b.Property(x => x.Gateway).HasMaxLength(64);
        b.Property(x => x.ColorTokenKey).IsRequired().HasMaxLength(64);
        b.HasIndex(x => x.VlanTag).IsUnique();
    }
}

internal sealed class WlanConfiguration : IEntityTypeConfiguration<WlanEntity>
{
    public void Configure(EntityTypeBuilder<WlanEntity> b)
    {
        b.ToTable("Wlans");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Ssid).IsRequired().HasMaxLength(64);
        b.Property(x => x.Security).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.Band).HasConversion<string>().HasMaxLength(16);
        b.HasIndex(x => x.Ssid).IsUnique();
        b.HasIndex(x => x.NetworkId);
        // No se borra una red con SSID vinculados (igual que MockNetworkService).
        b.HasOne(x => x.Network).WithMany().HasForeignKey(x => x.NetworkId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class PortAssignmentConfiguration : IEntityTypeConfiguration<PortAssignmentEntity>
{
    public void Configure(EntityTypeBuilder<PortAssignmentEntity> b)
    {
        b.ToTable("PortAssignments");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Label).IsRequired().HasMaxLength(160);
        b.HasIndex(x => x.FloorId);
        b.HasIndex(x => x.NetworkId);
        b.HasIndex(x => x.PortId);
        b.HasIndex(x => x.OutletId);
        b.HasOne(x => x.Floor).WithMany().HasForeignKey(x => x.FloorId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Port).WithMany().HasForeignKey(x => x.PortId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Outlet).WithMany().HasForeignKey(x => x.OutletId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Network).WithMany().HasForeignKey(x => x.NetworkId).OnDelete(DeleteBehavior.Cascade);
    }
}

// ------------------------------------------------------------------ librería

internal sealed class DeviceTemplateConfiguration : IEntityTypeConfiguration<DeviceTemplateEntity>
{
    public void Configure(EntityTypeBuilder<DeviceTemplateEntity> b)
    {
        b.ToTable("DeviceTemplates");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Vendor).IsRequired().HasMaxLength(64);
        b.Property(x => x.Model).IsRequired().HasMaxLength(128);
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32);
        b.HasIndex(x => new { x.Vendor, x.Model }).IsUnique();
    }
}

internal sealed class TemplatePortConfiguration : IEntityTypeConfiguration<TemplatePortEntity>
{
    public void Configure(EntityTypeBuilder<TemplatePortEntity> b)
    {
        b.ToTable("TemplatePorts");
        b.HasKey(x => new { x.TemplateId, x.Face, x.Number });
        b.Property(x => x.Face).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Medium).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Label).HasMaxLength(64);
        b.HasOne(x => x.Template).WithMany(t => t.Ports).HasForeignKey(x => x.TemplateId).OnDelete(DeleteBehavior.Cascade);
    }
}

// ------------------------------------------------------------------ proyectos

internal sealed class ProjectConfiguration : IEntityTypeConfiguration<ProjectEntity>
{
    public void Configure(EntityTypeBuilder<ProjectEntity> b)
    {
        b.ToTable("Projects");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Code).IsRequired().HasMaxLength(32);
        b.Property(x => x.Name).IsRequired().HasMaxLength(128);
        b.Property(x => x.Customer).IsRequired().HasMaxLength(128);
        b.Property(x => x.Status).IsRequired().HasMaxLength(32);
        b.HasIndex(x => x.Code).IsUnique();
        b.HasIndex(x => x.OrganizationId); // P3 · ORC-229 (sin FK: evita reconstruir Projects)
    }
}

internal sealed class ProjectSiteConfiguration : IEntityTypeConfiguration<ProjectSiteEntity>
{
    public void Configure(EntityTypeBuilder<ProjectSiteEntity> b)
    {
        b.ToTable("ProjectSites");
        b.HasKey(x => new { x.ProjectId, x.SiteId });
        b.HasIndex(x => x.SiteId);
        b.HasOne(x => x.Project).WithMany(p => p.Sites).HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Site).WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ProjectRackConfiguration : IEntityTypeConfiguration<ProjectRackEntity>
{
    public void Configure(EntityTypeBuilder<ProjectRackEntity> b)
    {
        b.ToTable("ProjectRacks");
        b.HasKey(x => new { x.ProjectId, x.RackId });
        b.HasIndex(x => x.RackId);
        b.HasOne(x => x.Project).WithMany(p => p.Racks).HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.Rack).WithMany().HasForeignKey(x => x.RackId).OnDelete(DeleteBehavior.Cascade);
    }
}

// ------------------------------------------------------------------ usuarios y permisos

internal sealed class RoleConfiguration : IEntityTypeConfiguration<RoleEntity>
{
    public void Configure(EntityTypeBuilder<RoleEntity> b)
    {
        b.ToTable("Roles");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Role).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.DisplayName).IsRequired().HasMaxLength(64);
        // Flags combinables: se guardan como entero.
        b.Property(x => x.DefaultPermissions).HasConversion<int>();
        b.HasIndex(x => x.Role).IsUnique();
    }
}

internal sealed class UserConfiguration : IEntityTypeConfiguration<UserEntity>
{
    public void Configure(EntityTypeBuilder<UserEntity> b)
    {
        b.ToTable("Users");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Name).IsRequired().HasMaxLength(128);
        b.Property(x => x.Email).IsRequired().HasMaxLength(256);
        b.Property(x => x.Role).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.Permissions).HasConversion<int>();
        b.Property(x => x.LastSeen).HasSortableConversion();
        b.Property(x => x.Scope).HasMaxLength(256);
        b.Property(x => x.PasswordHash).HasMaxLength(256);
        b.Property(x => x.ScopeLevel).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.PreferredLanguage).HasMaxLength(RackPulse.Contracts.Localization.SupportedLanguages.MaxLength); // P3 · ORC-222
        b.HasIndex(x => x.Email).IsUnique();
    }
}

// ------------------------------------------------------------------ configuración

internal sealed class AppSettingsConfiguration : IEntityTypeConfiguration<AppSettingsEntity>
{
    public void Configure(EntityTypeBuilder<AppSettingsEntity> b)
    {
        b.ToTable("AppSettings", t =>
        {
            t.HasCheckConstraint("CK_AppSettings_Singleton", "\"Id\" = 1");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Theme).IsRequired().HasMaxLength(16);
        b.Property(x => x.MapProvider).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.MapStyleUrl).IsRequired().HasMaxLength(512);
        b.Property(x => x.MapTileUrlTemplate).IsRequired().HasMaxLength(512);
        b.Property(x => x.MapAttribution).IsRequired().HasMaxLength(256);
    }
}

internal sealed class SeedHistoryConfiguration : IEntityTypeConfiguration<SeedHistoryEntity>
{
    public void Configure(EntityTypeBuilder<SeedHistoryEntity> b)
    {
        b.ToTable("SeedHistory");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasMaxLength(64);
        b.Property(x => x.AppliedAt).HasSortableConversion();
    }
}

// ------------------------------------------------------------------ pagos y suscripciones 24x7

internal sealed class PlanConfiguration : IEntityTypeConfiguration<PlanEntity>
{
    public void Configure(EntityTypeBuilder<PlanEntity> b)
    {
        b.ToTable("Plans");
        b.HasKey(x => x.Plan);
        b.Property(x => x.Plan).HasConversion<string>().HasMaxLength(32).ValueGeneratedNever();
        b.Property(x => x.Name).IsRequired().HasMaxLength(64);
        b.Property(x => x.MonthlyPrice).HasCentsConversion().HasColumnName("MonthlyPriceCents");
        b.Property(x => x.SlaBadge).IsRequired().HasMaxLength(128);
        b.Property(x => x.Features).HasJsonListConversion().HasColumnName("FeaturesJson");
    }
}

internal sealed class CustomerConfiguration : IEntityTypeConfiguration<CustomerEntity>
{
    public void Configure(EntityTypeBuilder<CustomerEntity> b)
    {
        b.ToTable("Customers");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Name).IsRequired().HasMaxLength(128);
        b.Property(x => x.TaxIdMasked).IsRequired().HasMaxLength(32);
        b.Property(x => x.Email).IsRequired().HasMaxLength(256);
        b.Property(x => x.Phone).IsRequired().HasMaxLength(32);
        b.Property(x => x.ContactName).IsRequired().HasMaxLength(128);
        b.Property(x => x.SiteLocation).IsRequired();
        b.Property(x => x.SpecialCareNotes).IsRequired();
        b.HasIndex(x => x.Name);
    }
}

internal sealed class SubscriptionConfiguration : IEntityTypeConfiguration<SubscriptionEntity>
{
    public void Configure(EntityTypeBuilder<SubscriptionEntity> b)
    {
        b.ToTable("Subscriptions");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Plan).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
        b.HasIndex(x => x.CustomerId);
        b.HasIndex(x => x.Plan);
        b.HasOne(x => x.Customer).WithMany(c => c.Subscriptions).HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(x => x.PlanInfo).WithMany().HasForeignKey(x => x.Plan).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class InvoiceConfiguration : IEntityTypeConfiguration<InvoiceEntity>
{
    public void Configure(EntityTypeBuilder<InvoiceEntity> b)
    {
        b.ToTable("Invoices");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Number).IsRequired().HasMaxLength(32);
        b.Property(x => x.Amount).HasCentsConversion().HasColumnName("AmountCents");
        b.Property(x => x.Status).IsRequired().HasMaxLength(32);
        b.HasIndex(x => x.Number).IsUnique();
        b.HasIndex(x => x.CustomerId);
        b.HasOne(x => x.Customer).WithMany(c => c.Invoices).HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
    }
}

// ------------------------------------------------------------------ actividad / logs

internal sealed class ActivityEntryConfiguration : IEntityTypeConfiguration<ActivityEntryEntity>
{
    public void Configure(EntityTypeBuilder<ActivityEntryEntity> b)
    {
        b.ToTable("ActivityEntries");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.At).HasSortableConversion();
        b.Property(x => x.Severity).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Category).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.UserName).IsRequired().HasMaxLength(128);
        b.Property(x => x.Message).IsRequired();
        b.Property(x => x.Target).HasMaxLength(256);
        b.HasIndex(x => x.At);
        b.HasIndex(x => new { x.Category, x.At });
        b.HasIndex(x => x.UserId);
        b.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.SetNull);
    }
}
