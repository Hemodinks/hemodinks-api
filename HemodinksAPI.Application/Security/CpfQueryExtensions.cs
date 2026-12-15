using HemodinksAPI.Application.Data;
using HemodinksAPI.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace HemodinksAPI.Application.Security;

public static class CpfQueryExtensions
{
    /// <summary>
    /// Filtro de unicidade de CPF. Fase 1 do #227: a coluna legada ainda e a fonte da verdade e linhas
    /// gravadas por uma imagem anterior (rollback ou janela blue/green) podem estar sem hash, por isso a
    /// comparacao em texto continua aqui. Unico ponto autorizado pelo teste de arquitetura; remover na fase 2.
    /// </summary>
    public static IQueryable<User> WhereCpfMatches(this IQueryable<User> users, IUserDbContext context, string normalizedCpf)
    {
        var cpfHashes = context.ComputeCpfLookupHashCandidates(normalizedCpf);
        return users.Where(user => (user.CpfHash != null && cpfHashes.Contains(user.CpfHash)) || user.Cpf == normalizedCpf);
    }

    /// <summary>
    /// #544: quais CPFs da lista ja pertencem a um usuario (ativo ou nao), numa unica consulta. Mesma regra de
    /// <see cref="WhereCpfMatches"/>, sob o filtro de tenant da consulta recebida; so devolve CPFs da propria lista.
    /// </summary>
    public static async Task<HashSet<string>> FindExistingCpfsAsync(this IQueryable<User> users, IUserDbContext context,
        IReadOnlyCollection<string> normalizedCpfs, CancellationToken cancellationToken)
    {
        var cpfs = normalizedCpfs.ToHashSet(StringComparer.Ordinal);
        if (cpfs.Count == 0)
            return cpfs;
        var porHash = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var cpf in cpfs)
            foreach (var hash in context.ComputeCpfLookupHashCandidates(cpf))
                porHash.TryAdd(hash, cpf);
        var hashes = porHash.Keys.ToArray();
        var textos = cpfs.ToArray();
        var encontrados = await users.AsNoTracking()
            .Where(user => (user.CpfHash != null && hashes.Contains(user.CpfHash)) || (user.Cpf != null && textos.Contains(user.Cpf)))
            .Select(user => new { user.CpfHash, user.Cpf })
            .ToListAsync(cancellationToken);
        var existentes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in encontrados)
        {
            if (item.CpfHash is not null && porHash.TryGetValue(item.CpfHash, out var porHashCpf))
                existentes.Add(porHashCpf);
            if (item.Cpf is not null && cpfs.Contains(item.Cpf))
                existentes.Add(item.Cpf);
        }
        return existentes;
    }
}
