using HemodinksAPI.Domain.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HemodinksAPI.Infrastructure.Data.Configurations;

internal sealed class InscricaoPushConfiguration : IEntityTypeConfiguration<InscricaoPush>
{
    public void Configure(EntityTypeBuilder<InscricaoPush> entity)
    {
        entity.ToTable("InscricoesPush");
        entity.HasKey(e => e.Id);
        entity.Property(e => e.ClinicaId).IsRequired();
        entity.Property(e => e.Endpoint).IsRequired().HasMaxLength(1024);
        entity.Property(e => e.EndpointHash).IsRequired().HasMaxLength(64).IsUnicode(false);
        entity.Property(e => e.CriadaEm).IsRequired();
        entity.Property(e => e.AtualizadaEm).IsRequired();

        entity.HasIndex(e => new { e.ClinicaId, e.EndpointHash }).IsUnique();
        entity.HasIndex(e => new { e.ClinicaId, e.UserId });

        entity.HasOne(e => e.Clinica)
            .WithMany()
            .HasForeignKey(e => e.ClinicaId)
            .OnDelete(DeleteBehavior.Restrict);

        entity.HasOne(e => e.User)
            .WithMany()
            .HasForeignKey(e => e.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
