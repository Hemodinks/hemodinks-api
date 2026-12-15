using HemodinksAPI.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Data;

public interface ITemporaryAccessDbContext : IPasswordCredentialDbContext, ICredentialRevocationDbContext
{
    DbSet<AuditoriaPlataforma> AuditoriasPlataforma { get; }
}
