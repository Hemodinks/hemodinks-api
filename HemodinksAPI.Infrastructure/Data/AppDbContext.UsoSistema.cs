using HemodinksAPI.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Infrastructure.Data;

public partial class AppDbContext
{
    public DbSet<UsoSistemaContador> UsoSistemaContadores { get; set; } = null!;

    // Incremento atômico do contador. Em banco relacional, o UPDATE soma no próprio banco (requisições
    // concorrentes não perdem contagem); se a linha ainda não existe, insere, e quem perder a corrida do índice
    // único volta ao UPDATE. O filtro de tenant vale para o UPDATE e o SaveChanges valida o ClinicaId do INSERT.
    // No InMemory dos testes de endpoint (sem ExecuteUpdate) usa a entidade rastreada.
    public async Task IncrementarUsoSistemaAsync(int clinicaId, DateOnly dia, string chave, int quantidade, CancellationToken cancellationToken)
    {
        const int maxTentativas = 3;
        for (var tentativa = 1; ; tentativa++)
        {
            var existente = UsoSistemaContadores.Where(item => item.ClinicaId == clinicaId && item.Dia == dia && item.Chave == chave);
            if (Database.IsRelational())
            {
                if (await existente.ExecuteUpdateAsync(set => set.SetProperty(item => item.Total, item => item.Total + quantidade), cancellationToken) > 0)
                    return;
            }
            else if (await existente.SingleOrDefaultAsync(cancellationToken) is { } rastreado)
            {
                rastreado.Total += quantidade;
                await SaveChangesAsync(cancellationToken);
                return;
            }

            var novo = new UsoSistemaContador { ClinicaId = clinicaId, Dia = dia, Chave = chave, Total = quantidade };
            UsoSistemaContadores.Add(novo);
            try
            {
                await SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateException) when (tentativa < maxTentativas)
            {
                // Outra requisição criou a linha entre o UPDATE e o INSERT: a próxima volta soma nela.
                Entry(novo).State = EntityState.Detached;
            }
        }
    }

    // Remove o que ficou fora da retenção. Respeita o filtro de tenant: no contexto da requisição, só a clínica
    // ativa; no PlatformDbContext, todas.
    public async Task<int> RemoverUsoSistemaAnteriorAsync(DateOnly limite, CancellationToken cancellationToken)
    {
        var expirados = UsoSistemaContadores.Where(item => item.Dia < limite);
        if (Database.IsRelational())
            return await expirados.ExecuteDeleteAsync(cancellationToken);

        var itens = await expirados.ToListAsync(cancellationToken);
        UsoSistemaContadores.RemoveRange(itens);
        await SaveChangesAsync(cancellationToken);
        return itens.Count;
    }
}
