using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Exceptions;

namespace HemodinksAPI.Application.Features.UsoSistema;

public sealed record UsoSistemaEvento(string? Chave, int Quantidade);

// Registro do uso pela clínica ativa. O ClinicaId vem do contexto autenticado; o payload só traz chaves do catálogo.
public sealed class UsoSistemaService(IUsoSistemaDbContext context, IClinicaContext clinicaContext, UsoSistemaRetencao retencao,
    TimeProvider? timeProvider = null)
{
    public const int MaxEventosPorLote = 40;
    public const int MaxQuantidadePorEvento = 50;
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public async Task RegistrarAsync(IReadOnlyList<UsoSistemaEvento>? eventos, CancellationToken cancellationToken)
    {
        var clinicaId = clinicaContext.ClinicaId ?? throw new UnauthorizedAccessException("Sem clinica ativa");
        if (eventos == null || eventos.Count == 0) throw new BusinessRuleException("Informe ao menos um evento de uso.");
        if (eventos.Count > MaxEventosPorLote) throw new BusinessRuleException($"Envie no máximo {MaxEventosPorLote} eventos por vez.");
        if (eventos.Any(item => !UsoSistemaCatalogo.Contem(item.Chave) || item.Quantidade is < 1 or > MaxQuantidadePorEvento))
            throw new BusinessRuleException("Evento de uso inválido.");

        var agora = _time.GetUtcNow();
        var dia = UsoSistemaCatalogo.DiaBrasilia(agora);
        foreach (var grupo in eventos.GroupBy(item => item.Chave!, StringComparer.Ordinal))
        {
            var quantidade = Math.Min(grupo.Sum(item => item.Quantidade), MaxQuantidadePorEvento);
            await context.IncrementarUsoSistemaAsync(clinicaId, dia, grupo.Key, quantidade, cancellationToken);
        }

        // Uma vez por dia por clínica e processo, aproveitando o banco já acordado: apaga o que passou de 13 meses.
        if (retencao.DevePurgar(clinicaId, dia))
            await context.RemoverUsoSistemaAnteriorAsync(UsoSistemaCatalogo.LimiteRetencao(agora), cancellationToken);
    }
}

// Controle em memória de quando a retenção rodou pela última vez (por clínica). Singleton.
public sealed class UsoSistemaRetencao
{
    // Chave da limpeza feita pela leitura de plataforma (ClinicaId reais são positivos).
    public const int EscopoPlataforma = 0;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, DateOnly> _ultima = new();

    public bool DevePurgar(int clinicaId, DateOnly hoje)
    {
        while (true)
        {
            if (!_ultima.TryGetValue(clinicaId, out var ultima))
            {
                if (_ultima.TryAdd(clinicaId, hoje)) return true;
                continue;
            }
            if (ultima >= hoje) return false;
            if (_ultima.TryUpdate(clinicaId, hoje, ultima)) return true;
        }
    }
}
