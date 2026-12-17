using HemodinksAPI.Domain.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HemodinksAPI.Infrastructure.Data.Configurations;

internal sealed class UsoSistemaContadorConfiguration : IEntityTypeConfiguration<UsoSistemaContador>
{
    public void Configure(EntityTypeBuilder<UsoSistemaContador> entity)
    {
        entity.ToTable("UsoSistemaContadores");
        entity.HasKey(e => e.Id);
        entity.Property(e => e.ClinicaId).IsRequired();
        entity.Property(e => e.Dia).IsRequired();
        entity.Property(e => e.Chave).IsRequired().HasMaxLength(64).IsUnicode(false);
        entity.Property(e => e.Total).IsRequired();

        // Um contador por clínica, dia e chave (o incremento é atômico sobre esta linha).
        entity.HasIndex(e => new { e.ClinicaId, e.Dia, e.Chave }).IsUnique();
        // Retenção de 13 meses e leitura por período.
        entity.HasIndex(e => e.Dia);

        entity.HasOne(e => e.Clinica)
            .WithMany()
            .HasForeignKey(e => e.ClinicaId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
