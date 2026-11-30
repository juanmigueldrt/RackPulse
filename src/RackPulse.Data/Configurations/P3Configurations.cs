using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Users;
using RackPulse.Data.Entities;

namespace RackPulse.Data.Configurations;

// P3 (ORC-222 a ORC-229): tablas nuevas de P3SchemaUpdate.

internal sealed class OrganizationConfiguration : IEntityTypeConfiguration<OrganizationEntity>
{
    /// <summary>Instante fijo de la fila semilla (HasData exige valores constantes).</summary>
    internal static readonly DateTimeOffset SeedTimestamp = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);

    public void Configure(EntityTypeBuilder<OrganizationEntity> b)
    {
        b.ToTable("Organizations");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Name).IsRequired().HasMaxLength(OrganizationDefaults.NameMaxLength);
        b.Property(x => x.Slug).IsRequired().HasMaxLength(OrganizationDefaults.SlugMaxLength);
        b.Property(x => x.Description).HasMaxLength(OrganizationDefaults.DescriptionMaxLength);
        b.Property(x => x.CreatedAtUtc).HasSortableConversion();
        b.Property(x => x.UpdatedAtUtc).HasSortableConversion();
        b.HasIndex(x => x.Name).IsUnique();
        b.HasIndex(x => x.Slug).IsUnique();
        // Como mucho una organización por defecto.
        b.HasIndex(x => x.IsDefault).IsUnique().HasFilter("\"IsDefault\" = 1").HasDatabaseName("IX_Organizations_Default");

        // Fila semilla: la migración la inserta ANTES de añadir Sites.OrganizationId, así la FK es válida desde el
        // primer momento en bases ya pobladas. P3DataUpgrade la recrea si alguien la borrara.
        b.HasData(new OrganizationEntity
        {
            Id = OrganizationDefaults.DefaultOrganizationGuid,
            Name = OrganizationDefaults.DefaultName,
            Slug = OrganizationDefaults.DefaultSlug,
            Description = null,
            IsDefault = true,
            CreatedAtUtc = SeedTimestamp,
            UpdatedAtUtc = SeedTimestamp,
        });
    }
}

internal sealed class UserInvitationConfiguration : IEntityTypeConfiguration<UserInvitationEntity>
{
    public void Configure(EntityTypeBuilder<UserInvitationEntity> b)
    {
        b.ToTable("UserInvitations");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Email).IsRequired().HasMaxLength(256);
        b.Property(x => x.Name).HasMaxLength(128);
        b.Property(x => x.Role).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.Token).IsRequired().HasMaxLength(InvitationRules.TokenMaxLength);
        b.Property(x => x.InvitedByEmail).HasMaxLength(256);
        b.Property(x => x.CreatedAtUtc).HasSortableConversion();
        b.Property(x => x.ExpiresAtUtc).HasSortableConversion();
        b.Property(x => x.AcceptedAtUtc).HasSortableConversion();
        b.Property(x => x.RevokedAtUtc).HasSortableConversion();
        b.Property(x => x.LastSentAtUtc).HasSortableConversion();
        b.HasIndex(x => x.Token).IsUnique();
        b.HasIndex(x => x.Email);
        b.HasIndex(x => x.OrganizationId);
        b.HasIndex(x => x.InvitedByUserId);
        b.HasOne(x => x.Organization).WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne(x => x.InvitedBy).WithMany().HasForeignKey(x => x.InvitedByUserId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class NamingSchemeRuleConfiguration : IEntityTypeConfiguration<NamingSchemeRuleEntity>
{
    public void Configure(EntityTypeBuilder<NamingSchemeRuleEntity> b)
    {
        b.ToTable("NamingSchemeRules", t =>
        {
            t.HasCheckConstraint("CK_NamingSchemeRules_ZeroPadding", "\"ZeroPadding\" >= 0 AND \"ZeroPadding\" <= 6");
            t.HasCheckConstraint("CK_NamingSchemeRules_StartIndex", "\"StartIndex\" >= 0");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Category).IsRequired().HasMaxLength(64);
        b.Property(x => x.DisplayName).IsRequired().HasMaxLength(64);
        b.Property(x => x.Prefix).IsRequired().HasMaxLength(16);
        b.Property(x => x.Separator).IsRequired().HasMaxLength(4);
        b.Property(x => x.Pattern).HasMaxLength(128);
        b.Property(x => x.UpdatedAtUtc).HasSortableConversion();
        // Una regla por categoría y organización (las globales, OrganizationId NULL, las deduplica P3DataUpgrade:
        // SQLite trata los NULL como distintos en un índice único).
        b.HasIndex(x => new { x.OrganizationId, x.Category }).IsUnique();
        b.HasOne(x => x.Organization).WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}
