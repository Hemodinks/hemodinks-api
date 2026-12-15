using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Features.Cbhpm;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using MediatR;
using Microsoft.EntityFrameworkCore;
using HemodinksAPI.Domain.Exceptions;

namespace HemodinksAPI.Application.Features.Financeiro;

public sealed class SalvarConvenioProcedimentoPrecoCommandHandler(IFinanceFeatureDbContext db, IClinicaContext tenant)
    : IRequestHandler<SalvarConvenioProcedimentoPrecoCommand, ConvenioProcedimentoPrecoDto>
{
    public async Task<ConvenioProcedimentoPrecoDto> Handle(SalvarConvenioProcedimentoPrecoCommand request, CancellationToken ct)
    {
        if (request.ConvenioId <= 0 || string.IsNullOrWhiteSpace(request.CbhpmCodigo))
        {
            throw new BusinessRuleException("Convenio e codigo CBHPM sao obrigatorios.");
        }

        if (request.ValorNegociado < 0 || request.PercentualPrincipal < 0 || request.PercentualAuxiliar1 < 0 || request.PercentualAuxiliar2 < 0
            || request.VigenciaFinal < request.VigenciaInicio)
            throw new BusinessRuleException("Valores ou vigencia do preco sao invalidos.");
        // #541: so digitos, como nos procedimentos do paciente; "3.09.06" e "30906" sao o mesmo preco.
        var code = CbhpmCodigoUtils.NormalizeOptional(request.CbhpmCodigo)
            ?? throw new BusinessRuleException("Codigo CBHPM invalido.");
        if (code.Length > 20) throw new BusinessRuleException("Codigo CBHPM invalido.");
        // Convenio de outra clinica = 404 pelo filtro global (antes caia no bloqueio de FK, como erro interno).
        if (!await db.Convenios.AnyAsync(x => x.IdConvenio == request.ConvenioId, ct))
            throw new ResourceNotFoundException("Convenio nao encontrado.");
        var doConvenio = (await db.ConvenioProcedimentoPrecos.Where(x => x.ConvenioId == request.ConvenioId).ToListAsync(ct))
            .Where(x => x.Id != request.Id && CbhpmCodigoUtils.Normalize(x.CbhpmCodigo) == code).ToList();
        // Vigencia por dia, como no relatorio: fim e inicio no mesmo dia ja sao sobreposicao.
        var overlaps = request.Ativo && doConvenio.Any(x => x.Ativo
            && x.VigenciaInicio.Date <= (request.VigenciaFinal ?? DateTime.MaxValue).Date
            && (x.VigenciaFinal == null || x.VigenciaFinal.Value.Date >= request.VigenciaInicio.Date));
        if (overlaps) throw new BusinessRuleException("Ja existe preco ativo com vigencia sobreposta para o convenio e procedimento.");
        if (doConvenio.Any(x => (x.Ativo || request.Id.HasValue) && x.CbhpmCodigo == code && x.VigenciaInicio == request.VigenciaInicio))
            throw new BusinessRuleException("Ja existe preco deste procedimento com a mesma data de inicio.");
        var item = request.Id.HasValue
            ? await db.ConvenioProcedimentoPrecos.SingleOrDefaultAsync(x => x.Id == request.Id, ct)
                ?? throw new ResourceNotFoundException("Preco nao encontrado.")
            // Preco excluido (inativo) com a mesma data de inicio e reaproveitado: o indice unico nao aceita outro.
            : doConvenio.FirstOrDefault(x => !x.Ativo && x.CbhpmCodigo == code && x.VigenciaInicio == request.VigenciaInicio)
                ?? new ConvenioProcedimentoPreco { ClinicaId = tenant.GetRequiredClinicaId() };
        item.ConvenioId = request.ConvenioId; item.CbhpmCodigo = code; item.ValorNegociado = request.ValorNegociado;
        item.PercentualPrincipal = request.PercentualPrincipal; item.PercentualAuxiliar1 = request.PercentualAuxiliar1;
        item.PercentualAuxiliar2 = request.PercentualAuxiliar2; item.VigenciaInicio = request.VigenciaInicio;
        item.VigenciaFinal = request.VigenciaFinal; item.Ativo = request.Ativo; item.DataAtualizacao = DateTime.UtcNow;
        if (item.Id == 0) db.ConvenioProcedimentoPrecos.Add(item);
        await db.SaveChangesAsync(ct);
        return ToDto(item);
    }

    internal static ConvenioProcedimentoPrecoDto ToDto(ConvenioProcedimentoPreco x) => new(x.Id, x.ConvenioId,
        x.CbhpmCodigo, x.ValorNegociado, x.PercentualPrincipal, x.PercentualAuxiliar1, x.PercentualAuxiliar2,
        x.VigenciaInicio, x.VigenciaFinal, x.Ativo);
}

public sealed class ListarConvenioProcedimentoPrecosQueryHandler(IFinanceFeatureDbContext db)
    : IRequestHandler<ListarConvenioProcedimentoPrecosQuery, List<ConvenioProcedimentoPrecoDto>>
{
    public async Task<List<ConvenioProcedimentoPrecoDto>> Handle(ListarConvenioProcedimentoPrecosQuery request, CancellationToken ct)
    {
        var query = db.ConvenioProcedimentoPrecos.AsNoTracking();
        if (request.ConvenioId.HasValue) query = query.Where(x => x.ConvenioId == request.ConvenioId);
        var code = CbhpmCodigoUtils.NormalizeOptional(request.CbhpmCodigo);
        return (await query.OrderBy(x => x.CbhpmCodigo).ThenByDescending(x => x.VigenciaInicio).ToListAsync(ct))
            .Where(x => code is null || CbhpmCodigoUtils.Normalize(x.CbhpmCodigo) == code)
            .Select(SalvarConvenioProcedimentoPrecoCommandHandler.ToDto).ToList();
    }
}


