using HemodinksAPI.Domain.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HemodinksAPI.Infrastructure.Data.Configurations;

internal sealed class RegistroEnvioConfiguration : IEntityTypeConfiguration<RegistroEnvio>
{
    public void Configure(EntityTypeBuilder<RegistroEnvio> entity)
    {
        entity.ToTable("RegistrosEnvio");
        entity.HasKey(item => item.Id);
        entity.Property(item => item.ClinicaId).IsRequired();
        entity.Property(item => item.Canal).IsRequired().HasMaxLength(20);
        entity.Property(item => item.Tipo).IsRequired().HasMaxLength(40);
        entity.Property(item => item.Status).IsRequired().HasMaxLength(20);
        entity.Property(item => item.MotivoFalha).HasMaxLength(40);
        entity.Property(item => item.RemetenteNome).HasMaxLength(200);
        entity.Property(item => item.DestinatarioNome).HasMaxLength(200);
        entity.Property(item => item.DestinatarioEmail).HasMaxLength(320);
        entity.Property(item => item.CriadoEmUtc).IsRequired();

        entity.HasIndex(item => new { item.ClinicaId, item.CriadoEmUtc });
        entity.HasIndex(item => new { item.ClinicaId, item.Canal, item.Status, item.CriadoEmUtc });

        entity.HasOne(item => item.Clinica)
            .WithMany()
            .HasForeignKey(item => item.ClinicaId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
