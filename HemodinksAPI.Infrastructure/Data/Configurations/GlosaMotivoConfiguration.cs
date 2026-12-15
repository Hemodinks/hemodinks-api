using HemodinksAPI.Domain.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HemodinksAPI.Infrastructure.Data.Configurations;

// #517: motivos de glosa por clinica (lista inicial + cadastrados pelo usuario).
internal sealed class GlosaMotivoConfiguration : IEntityTypeConfiguration<GlosaMotivo>
{
    public void Configure(EntityTypeBuilder<GlosaMotivo> entity)
    {
        entity.ToTable("MotivosGlosa");

        entity.HasKey(e => e.Id);

        entity.Property(e => e.ClinicaId)
            .IsRequired();

        entity.Property(e => e.Descricao)
            .IsRequired()
            .HasMaxLength(GlosaMotivo.DescricaoMaxLength);

        entity.Property(e => e.JustificativaRecurso)
            .HasMaxLength(GlosaMotivo.JustificativaRecursoMaxLength);

        entity.HasIndex(e => new { e.ClinicaId, e.Descricao })
            .IsUnique();

        entity.HasOne(e => e.Clinica)
            .WithMany()
            .HasForeignKey(e => e.ClinicaId)
            .OnDelete(DeleteBehavior.Restrict);

        entity.HasData(GlosaMotivo.Padrao.Select((descricao, index) =>
            new GlosaMotivo { Id = index + 1, ClinicaId = Clinica.DefaultId, Descricao = descricao }));
    }
}
