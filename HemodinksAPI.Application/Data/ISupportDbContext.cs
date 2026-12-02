using HemodinksAPI.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Data;

// Suporte: quem envia (Users, filtrado pela clínica do contexto), a clínica de origem e as notificações de
// plataforma (destinatário = identidade global do SuperAdmin; tabela fora do filtro de clínica).
public interface ISupportDbContext : IUnitOfWork
{
    DbSet<User> Users { get; }
    DbSet<Clinica> Clinicas { get; }
    DbSet<UsuarioGlobal> UsuariosGlobais { get; }
    DbSet<NotificacaoPlataforma> NotificacoesPlataforma { get; }
}
