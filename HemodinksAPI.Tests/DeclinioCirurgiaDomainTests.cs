using HemodinksAPI.Domain.Exceptions;
using HemodinksAPI.Domain.Models;

namespace HemodinksAPI.Tests;

public sealed class DeclinioCirurgiaDomainTests
{
    [Fact]
    public void Declinar_GuardaDataEMotivo_ColunaSegueNaoConsolidada()
    {
        var paciente = new Paciente { NomePaciente = "Synthetic" };
        paciente.Declinar(new DateTime(2026, 12, 1), MotivoDeclinio.DesistenciaPaciente);

        Assert.Equal(new DateTime(2026, 12, 1), paciente.DataDeclinio);
        Assert.Equal(MotivoDeclinio.DesistenciaPaciente, paciente.MotivoDeclinio);
        Assert.Equal(StatusCirurgia.NaoConsolidada, paciente.StatusCirurgia);
        Assert.Equal(StatusCirurgia.Declinada, StatusCirurgiaRules.Exibido(paciente.DataAtendimento, paciente.DataDeclinio));
    }

    [Fact]
    public void Declinar_DeNovo_TrocaSoOMotivo()
    {
        var paciente = new Paciente { NomePaciente = "Synthetic" };
        paciente.Declinar(new DateTime(2026, 12, 1), MotivoDeclinio.DesistenciaPaciente);
        paciente.Declinar(new DateTime(2026, 12, 5), MotivoDeclinio.Obito);

        Assert.Equal(new DateTime(2026, 12, 1), paciente.DataDeclinio);
        Assert.Equal(MotivoDeclinio.Obito, paciente.MotivoDeclinio);
    }

    [Fact]
    public void Declinar_Consolidada_OuMotivoInvalido_Recusa()
    {
        var consolidada = new Paciente { NomePaciente = "Synthetic", DataAtendimento = new DateTime(2026, 11, 27) };
        Assert.Throws<BusinessRuleException>(() => consolidada.Declinar(new DateTime(2026, 12, 1), MotivoDeclinio.Outro));
        Assert.Null(consolidada.DataDeclinio);

        var paciente = new Paciente { NomePaciente = "Synthetic" };
        Assert.Throws<BusinessRuleException>(() => paciente.Declinar(new DateTime(2026, 12, 1), (MotivoDeclinio)99));
        Assert.Null(paciente.DataDeclinio);
    }

    [Fact]
    public void Declinar_Outro_ExigeDescricaoAte500_EDesfazerLimpa()
    {
        var paciente = new Paciente { NomePaciente = "Synthetic" };
        Assert.Throws<BusinessRuleException>(() => paciente.Declinar(new DateTime(2026, 12, 1), MotivoDeclinio.Outro));
        Assert.Throws<BusinessRuleException>(() => paciente.Declinar(new DateTime(2026, 12, 1), MotivoDeclinio.Outro, "   "));
        Assert.Throws<BusinessRuleException>(() => paciente.Declinar(new DateTime(2026, 12, 1), MotivoDeclinio.Outro, new string('x', 501)));
        Assert.Null(paciente.DataDeclinio);

        paciente.Declinar(new DateTime(2026, 12, 1), MotivoDeclinio.Outro, "  Mudou de cidade  ");
        Assert.Equal("Mudou de cidade", paciente.DescricaoMotivoDeclinio);
        paciente.Declinar(new DateTime(2026, 12, 1), MotivoDeclinio.Outro, new string('x', 500));
        Assert.Equal(500, paciente.DescricaoMotivoDeclinio!.Length);

        // Trocar para um motivo do catálogo apaga a descrição; descrição com outro motivo é recusada.
        Assert.Throws<BusinessRuleException>(() => paciente.Declinar(new DateTime(2026, 12, 1), MotivoDeclinio.Obito, "texto"));
        Assert.Equal(MotivoDeclinio.Outro, paciente.MotivoDeclinio);
        paciente.Declinar(new DateTime(2026, 12, 1), MotivoDeclinio.Obito);
        Assert.Null(paciente.DescricaoMotivoDeclinio);

        paciente.Declinar(new DateTime(2026, 12, 1), MotivoDeclinio.Outro, "Synthetic");
        Assert.True(paciente.DesfazerDeclinio());
        Assert.Null(paciente.DescricaoMotivoDeclinio);
    }

    [Fact]
    public void DesfazerDeclinio_VoltaANaoConsolidada_EIdempotente()
    {
        var paciente = new Paciente { NomePaciente = "Synthetic" };
        Assert.False(paciente.DesfazerDeclinio());

        paciente.Declinar(new DateTime(2026, 12, 1), MotivoDeclinio.SemAutorizacaoConvenio);
        Assert.True(paciente.DesfazerDeclinio());
        Assert.Null(paciente.DataDeclinio);
        Assert.Null(paciente.MotivoDeclinio);
        Assert.Equal(StatusCirurgia.NaoConsolidada, StatusCirurgiaRules.Exibido(paciente.DataAtendimento, paciente.DataDeclinio));
    }

    [Theory]
    [InlineData(true, true, StatusCirurgia.Consolidada)]
    [InlineData(true, false, StatusCirurgia.Consolidada)]
    [InlineData(false, true, StatusCirurgia.Declinada)]
    [InlineData(false, false, StatusCirurgia.NaoConsolidada)]
    public void Exibido_ConsolidacaoVenceDeclinio(bool consolidada, bool declinada, StatusCirurgia esperado)
    {
        // Consolidada com data de declínio órfã só acontece se a API anterior consolidar depois de um rollback.
        Assert.Equal(esperado, StatusCirurgiaRules.Exibido(
            consolidada ? new DateTime(2026, 11, 27) : null, declinada ? new DateTime(2026, 12, 1) : null));
    }
}
