using HemodinksAPI.Domain.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HemodinksAPI.Infrastructure.Data.Configurations;

internal sealed class NotificacaoPlataformaConfiguration : IEntityTypeConfiguration<NotificacaoPlataforma>
{
    public void Configure(EntityTypeBuilder<NotificacaoPlataforma> entity)
    {
        entity.ToTable("NotificacoesPlataforma");
        entity.HasKey(item => item.Id);
        entity.Property(item => item.Tipo).IsRequired().HasMaxLength(32);
        entity.Property(item => item.Titulo).IsRequired().HasMaxLength(200);
        entity.Property(item => item.Resumo).IsRequired().HasMaxLength(400);
        entity.Property(item => item.DataCadastro).IsRequired().HasDefaultValueSql("GETUTCDATE()");

        entity.HasIndex(item => new { item.UsuarioGlobalId, item.LidaEm, item.DataCadastro });

        entity.HasOne(item => item.UsuarioGlobal)
            .WithMany()
            .HasForeignKey(item => item.UsuarioGlobalId)
            .OnDelete(DeleteBehavior.Cascade);
        entity.HasOne(item => item.Clinica)
            .WithMany()
            .HasForeignKey(item => item.ClinicaId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
