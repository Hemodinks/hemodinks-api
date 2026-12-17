using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HemodinksAPI.Application.Features.UsoSistema;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HemodinksAPI.Tests;

// Uso do sistema: contadores agregados por clínica e dia; registro pela clínica ativa, leitura só do SuperAdmin.
public sealed class UsoSistemaTests : ApiEndpointTestBase
{
    private const string Registro = "/api/uso-sistema/eventos";
    private const string Resumo = "/api/platform/uso-sistema";

    [Fact]
    public async Task Register_CountsInTheAuthenticatedClinic_AndIgnoresClinicaIdFromPayload()
    {
        using var factory = new HemodinksApiFactory();
        var beta = await SeedClinicaBetaAsync(factory);
        using var admin = factory.CreateClient();
        await AuthenticateAsync(admin, Clinica.DefaultSlug);
        using var doctor = factory.CreateClient();
        await AuthenticateAsync(doctor, beta.Slug, "dra.beta@hemodinks.com");

        // A clínica do payload é ignorada: conta na clínica da sessão (padrão), nunca na Beta.
        using (var response = await admin.PostAsJsonAsync(Registro, new
        {
            clinicaId = beta.Id,
            eventos = new object[]
            {
                new { chave = "tela:pacientes", quantidade = 2, clinicaId = beta.Id },
                new { chave = "tela:pacientes", quantidade = 1 },
                new { chave = "acao:calculadora", quantidade = 1 },
            }
        }))
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await doctor.PostAsJsonAsync(Registro,
            new { eventos = new[] { new { chave = "tela:pacientes", quantidade = 1 } } })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync(Registro,
            new { eventos = new[] { new { chave = "tela:pacientes", quantidade = 4 } } })).StatusCode);

        var contadores = await CountersAsync(factory);
        Assert.Equal(3, contadores.Count);
        Assert.Equal(7, contadores.Single(item => item.ClinicaId == Clinica.DefaultId && item.Chave == "tela:pacientes").Total);
        Assert.Equal(1, contadores.Single(item => item.ClinicaId == Clinica.DefaultId && item.Chave == "acao:calculadora").Total);
        Assert.Equal(1, contadores.Single(item => item.ClinicaId == beta.Id && item.Chave == "tela:pacientes").Total);
        Assert.All(contadores, item => Assert.Equal(UsoSistemaCatalogo.DiaBrasilia(DateTimeOffset.UtcNow), item.Dia));
    }

    [Fact]
    public async Task Register_RejectsKeysOutsideCatalog_InvalidQuantities_AndOversizedBatches()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, Clinica.DefaultSlug);

        object[] invalidos =
        [
            new { eventos = new[] { new { chave = "tela:pacientes/123", quantidade = 1 } } },
            new { eventos = new[] { new { chave = "Tela:Pacientes", quantidade = 1 } } },
            new { eventos = new[] { new { chave = "tela:pacientes", quantidade = 0 } } },
            new { eventos = new[] { new { chave = "tela:pacientes", quantidade = UsoSistemaService.MaxQuantidadePorEvento + 1 } } },
            new { eventos = Array.Empty<object>() },
            new { eventos = Enumerable.Range(0, UsoSistemaService.MaxEventosPorLote + 1).Select(_ => new { chave = "tela:pacientes", quantidade = 1 }).ToArray() },
            // Um item inválido recusa o lote inteiro.
            new { eventos = new[] { new { chave = "tela:pacientes", quantidade = 1 }, new { chave = "paciente:joao", quantidade = 1 } } },
        ];
        foreach (var body in invalidos)
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Registro, body)).StatusCode);
        Assert.Empty(await CountersAsync(factory));
    }

    [Fact]
    public async Task Register_CapsSummedQuantityPerKeyInOneBatch()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, Clinica.DefaultSlug);
        var eventos = Enumerable.Range(0, 5).Select(_ => new { chave = "acao:como-usar", quantidade = UsoSistemaService.MaxQuantidadePorEvento }).ToArray();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync(Registro, new { eventos })).StatusCode);
        Assert.Equal(UsoSistemaService.MaxQuantidadePorEvento, Assert.Single(await CountersAsync(factory)).Total);
    }

    [Fact]
    public async Task Register_RejectsPatient_WithoutCounting()
    {
        using var factory = new HemodinksApiFactory();
        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await db.Users.SingleAsync(item => item.Email == "gmarcone@gmail.com" && item.ClinicaId == Clinica.DefaultId);
            user.PerfilId = Perfil.PacientesId;
            await db.SaveChangesAsync();
        }
        using var patient = factory.CreateClient();
        await AuthenticateAsync(patient, Clinica.DefaultSlug);
        Assert.Equal(HttpStatusCode.Forbidden, (await patient.PostAsJsonAsync(Registro,
            new { eventos = new[] { new { chave = "tela:pacientes", quantidade = 1 } } })).StatusCode);
        Assert.Empty(await CountersAsync(factory));
    }

    [Fact]
    public async Task Register_RequiresAuthentication()
    {
        using var factory = new HemodinksApiFactory();
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(Registro,
            new { eventos = new[] { new { chave = "tela:pacientes", quantidade = 1 } } })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Resumo)).StatusCode);
    }

    [Fact]
    public async Task Summary_IsOnlyForSuperAdmin_NotForClinicAdminOrDoctor()
    {
        using var factory = new HemodinksApiFactory();
        var beta = await SeedClinicaBetaAsync(factory);
        using var doctor = factory.CreateClient();
        await AuthenticateAsync(doctor, beta.Slug, "dra.beta@hemodinks.com");
        // Mesma identidade do SuperAdmin, mas na clínica Beta com perfil Administrador: negado.
        using var betaAdmin = factory.CreateClient();
        await AuthenticateAsync(betaAdmin, beta.Slug);
        Assert.Equal(HttpStatusCode.Forbidden, (await doctor.GetAsync(Resumo)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await betaAdmin.GetAsync(Resumo)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await betaAdmin.GetAsync($"{Resumo}?clinicaId={beta.Id}")).StatusCode);
    }

    [Fact]
    public async Task Summary_AggregatesAllClinics_FiltersByClinic_AndReportsDaysWithoutUse()
    {
        using var factory = new HemodinksApiFactory();
        var beta = await SeedClinicaBetaAsync(factory);
        var hoje = UsoSistemaCatalogo.DiaBrasilia(DateTimeOffset.UtcNow);
        await SeedCountersAsync(factory,
            (Clinica.DefaultId, hoje, "tela:pacientes", 5),
            (beta.Id, hoje.AddDays(-1), "tela:pacientes", 3),
            (beta.Id, hoje.AddDays(-40), "acao:calculadora", 2),
            (Clinica.DefaultId, hoje.AddMonths(-UsoSistemaCatalogo.RetencaoMeses).AddDays(-1), "acao:como-usar", 9));
        using var superAdmin = factory.CreateClient();
        await AuthenticateAsync(superAdmin, Clinica.DefaultSlug);

        using (var all = JsonDocument.Parse(await (await superAdmin.GetAsync(Resumo)).Content.ReadAsStringAsync()))
        {
            var root = all.RootElement;
            Assert.Equal(8, root.GetProperty("total").GetInt32());
            var itens = root.GetProperty("itens").EnumerateArray().ToList();
            Assert.Equal(UsoSistemaCatalogo.Itens.Count, itens.Count);
            var pacientes = itens[0];
            Assert.Equal("tela:pacientes", pacientes.GetProperty("chave").GetString());
            Assert.Equal("tela", pacientes.GetProperty("tipo").GetString());
            Assert.Equal(8, pacientes.GetProperty("total").GetInt32());
            Assert.Equal(0, pacientes.GetProperty("diasSemUso").GetInt32());
            Assert.Equal(2, pacientes.GetProperty("porDia").GetArrayLength());
            // Fora do período padrão (30 dias), mas o último uso considera toda a retenção.
            var calculadora = itens.Single(item => item.GetProperty("chave").GetString() == "acao:calculadora");
            Assert.Equal(0, calculadora.GetProperty("total").GetInt32());
            Assert.Equal(40, calculadora.GetProperty("diasSemUso").GetInt32());
            // Período anterior (30 dias antes do início) e quebra por clínica.
            Assert.Equal(2, calculadora.GetProperty("totalAnterior").GetInt32());
            Assert.Equal(2, root.GetProperty("totalAnterior").GetInt32());
            Assert.Equal(hoje.AddDays(-59).ToString("yyyy-MM-dd"), root.GetProperty("inicioAnterior").GetString());
            Assert.Equal(hoje.AddDays(-30).ToString("yyyy-MM-dd"), root.GetProperty("fimAnterior").GetString());
            Assert.Equal(hoje.AddDays(-40).ToString("yyyy-MM-dd"), root.GetProperty("primeiroRegistro").GetString());
            var porClinica = pacientes.GetProperty("porClinica").EnumerateArray()
                .Select(item => (item.GetProperty("clinicaId").GetInt32(), item.GetProperty("total").GetInt32())).ToList();
            Assert.Equal([(Clinica.DefaultId, 5), (beta.Id, 3)], porClinica);
            Assert.Equal(0, calculadora.GetProperty("porClinica").GetArrayLength());
            // Nunca usado (o registro de 13 meses atrás foi apagado pela retenção).
            var comoUsar = itens.Single(item => item.GetProperty("chave").GetString() == "acao:como-usar");
            Assert.Equal(JsonValueKind.Null, comoUsar.GetProperty("ultimoUso").ValueKind);
            Assert.Equal(JsonValueKind.Null, comoUsar.GetProperty("diasSemUso").ValueKind);
            Assert.Contains(root.GetProperty("clinicas").EnumerateArray(), item => item.GetProperty("id").GetInt32() == beta.Id);
            Assert.DoesNotContain("gmarcone", root.GetRawText());
        }
        Assert.DoesNotContain(await CountersAsync(factory), item => item.Chave == "acao:como-usar");

        var inicio = hoje.AddDays(-60).ToString("yyyy-MM-dd");
        using var filtered = JsonDocument.Parse(await (await superAdmin.GetAsync($"{Resumo}?clinicaId={beta.Id}&inicio={inicio}")).Content.ReadAsStringAsync());
        Assert.Equal(5, filtered.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(beta.Id, filtered.RootElement.GetProperty("clinicaId").GetInt32());
        var betaPacientes = filtered.RootElement.GetProperty("itens").EnumerateArray().Single(item => item.GetProperty("chave").GetString() == "tela:pacientes");
        Assert.Equal(3, betaPacientes.GetProperty("total").GetInt32());
        Assert.Equal(1, betaPacientes.GetProperty("diasSemUso").GetInt32());
        // Filtrado por clínica: a quebra só traz a clínica escolhida.
        Assert.Equal(beta.Id, Assert.Single(betaPacientes.GetProperty("porClinica").EnumerateArray().ToList()).GetProperty("clinicaId").GetInt32());
        Assert.Equal(0, filtered.RootElement.GetProperty("totalAnterior").GetInt32());
        Assert.Equal(hoje.AddDays(-40).ToString("yyyy-MM-dd"), filtered.RootElement.GetProperty("primeiroRegistro").GetString());

        // Clínica padrão: o período anterior e o primeiro registro não somam a contagem da Beta.
        using var padrao = JsonDocument.Parse(await (await superAdmin.GetAsync($"{Resumo}?clinicaId={Clinica.DefaultId}")).Content.ReadAsStringAsync());
        Assert.Equal(0, padrao.RootElement.GetProperty("totalAnterior").GetInt32());
        Assert.Equal(hoje.ToString("yyyy-MM-dd"), padrao.RootElement.GetProperty("primeiroRegistro").GetString());
    }

    [Fact]
    public async Task Summary_RejectsInvertedPeriod()
    {
        using var factory = new HemodinksApiFactory();
        using var superAdmin = factory.CreateClient();
        await AuthenticateAsync(superAdmin, Clinica.DefaultSlug);
        Assert.Equal(HttpStatusCode.BadRequest, (await superAdmin.GetAsync($"{Resumo}?inicio=2026-12-10&fim=2026-12-01")).StatusCode);
        // Períodos que só invertem depois do corte: todo no futuro ou todo antes da retenção.
        Assert.Equal(HttpStatusCode.BadRequest, (await superAdmin.GetAsync($"{Resumo}?inicio=2099-01-01&fim=2099-01-10")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await superAdmin.GetAsync($"{Resumo}?inicio=2000-01-01&fim=2000-01-10")).StatusCode);
    }

    [Fact]
    public void Catalog_KeysAreUniqueBoundedAndTyped()
    {
        Assert.Equal(UsoSistemaCatalogo.Itens.Count, UsoSistemaCatalogo.Itens.Select(item => item.Chave).Distinct().Count());
        Assert.All(UsoSistemaCatalogo.Itens, item =>
        {
            Assert.Matches("^(tela|acao):[a-z0-9-]+$", item.Chave);
            Assert.True(item.Chave.Length <= 64);
            Assert.False(string.IsNullOrWhiteSpace(item.Nome));
        });
        Assert.False(UsoSistemaCatalogo.Contem(null));
        Assert.False(UsoSistemaCatalogo.Contem("tela:inexistente"));
    }

    [Fact]
    public void Retention_RunsOncePerClinicPerDay_AndDayUsesBrasiliaTime()
    {
        var retencao = new UsoSistemaRetencao();
        var dia = new DateOnly(2026, 12, 17);
        Assert.True(retencao.DevePurgar(1, dia));
        Assert.False(retencao.DevePurgar(1, dia));
        Assert.True(retencao.DevePurgar(2, dia));
        Assert.True(retencao.DevePurgar(1, dia.AddDays(1)));
        Assert.False(retencao.DevePurgar(1, dia));

        // 01:30 UTC de 18/12 ainda é 17/12 em Brasília (UTC-3).
        Assert.Equal(dia, UsoSistemaCatalogo.DiaBrasilia(new DateTimeOffset(2026, 12, 18, 1, 30, 0, TimeSpan.Zero)));
        Assert.Equal(new DateOnly(2025, 11, 17), UsoSistemaCatalogo.LimiteRetencao(new DateTimeOffset(2026, 12, 17, 15, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public async Task Increment_IsAtomicUnderConcurrency_OnRelationalDatabase_AndRespectsTenant()
    {
        var path = Path.Combine(Path.GetTempPath(), $"uso-sistema-{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={path};Pooling=False;Default Timeout=30";
        try
        {
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connectionString).Options;
            await using (var setup = new AppDbContext(options, ClinicaContextFactory.CreateDefaultResolved()))
            {
                await setup.Database.ExecuteSqlRawAsync("""
                    PRAGMA journal_mode=WAL;
                    CREATE TABLE Clinicas (Id INTEGER PRIMARY KEY, Nome TEXT);
                    INSERT INTO Clinicas VALUES (1, 'Padrao'), (2, 'Beta');
                    CREATE TABLE UsoSistemaContadores (Id INTEGER PRIMARY KEY AUTOINCREMENT, ClinicaId INTEGER NOT NULL,
                        Dia TEXT NOT NULL, Chave TEXT NOT NULL, Total INTEGER NOT NULL);
                    CREATE UNIQUE INDEX IX_UsoSistemaContadores_ClinicaId_Dia_Chave ON UsoSistemaContadores (ClinicaId, Dia, Chave);
                    """);
            }

            var dia = new DateOnly(2026, 12, 17);
            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
            {
                await using var context = new AppDbContext(options, ClinicaContextFactory.CreateDefaultResolved());
                for (var i = 0; i < 10; i++)
                    await context.IncrementarUsoSistemaAsync(Clinica.DefaultId, dia, "tela:pacientes", 2, CancellationToken.None);
            })));

            await using var check = new AppDbContext(options, ClinicaContextFactory.CreateDefaultResolved());
            var contador = await check.UsoSistemaContadores.SingleAsync();
            Assert.Equal(160, contador.Total);

            // A clínica ativa (padrão) não consegue gravar contador de outra clínica.
            await Assert.ThrowsAsync<InvalidOperationException>(() => check.IncrementarUsoSistemaAsync(2, dia, "tela:pacientes", 1, CancellationToken.None));
            Assert.Equal(1, await check.UsoSistemaContadores.IgnoreQueryFilters().CountAsync());
        }
        finally
        {
            foreach (var file in new[] { path, path + "-wal", path + "-shm" })
                if (File.Exists(file)) File.Delete(file);
        }
    }

    [Fact]
    public async Task Retention_OnRelationalDatabase_DeletesOnlyTheActiveClinicsExpiredRows_ButPlatformDeletesAll()
    {
        var path = Path.Combine(Path.GetTempPath(), $"uso-retencao-{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={path};Pooling=False";
        try
        {
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connectionString).Options;
            var limite = new DateOnly(2025, 11, 17);
            await using (var setup = new AppDbContext(options, ClinicaContextFactory.CreateDefaultResolved()))
            {
                await setup.Database.ExecuteSqlRawAsync("""
                    CREATE TABLE UsoSistemaContadores (Id INTEGER PRIMARY KEY AUTOINCREMENT, ClinicaId INTEGER NOT NULL,
                        Dia TEXT NOT NULL, Chave TEXT NOT NULL, Total INTEGER NOT NULL);
                    INSERT INTO UsoSistemaContadores (ClinicaId, Dia, Chave, Total) VALUES
                        (1, '2025-11-16', 'tela:pacientes', 1), (1, '2025-11-17', 'tela:pacientes', 2),
                        (2, '2025-11-16', 'tela:pacientes', 3), (2, '2026-12-17', 'tela:pacientes', 4);
                    """);
            }

            await using (var tenant = new AppDbContext(options, ClinicaContextFactory.CreateDefaultResolved()))
                Assert.Equal(1, await tenant.RemoverUsoSistemaAnteriorAsync(limite, CancellationToken.None));
            await using (var platform = new PlatformDbContext(options))
            {
                // A linha expirada da clínica 2 sobreviveu à limpeza da clínica 1; a de plataforma a remove.
                Assert.Equal(3, await platform.UsoSistemaContadores.CountAsync());
                Assert.Equal(1, await platform.RemoverUsoSistemaAnteriorAsync(limite, CancellationToken.None));
                Assert.Equal([2, 4], await platform.UsoSistemaContadores.OrderBy(item => item.Total).Select(item => item.Total).ToListAsync());
            }
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Retention_PlatformReadRunsOncePerDay()
    {
        var retencao = new UsoSistemaRetencao();
        var dia = new DateOnly(2026, 12, 17);
        Assert.True(retencao.DevePurgar(UsoSistemaRetencao.EscopoPlataforma, dia));
        Assert.False(retencao.DevePurgar(UsoSistemaRetencao.EscopoPlataforma, dia));
        Assert.True(retencao.DevePurgar(Clinica.DefaultId, dia));
    }

    private static async Task<List<UsoSistemaContador>> CountersAsync(HemodinksApiFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().UsoSistemaContadores.AsNoTracking().ToListAsync();
    }

    private static async Task SeedCountersAsync(HemodinksApiFactory factory, params (int ClinicaId, DateOnly Dia, string Chave, int Total)[] items)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ClinicaContext>().SetPlatformScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        foreach (var item in items)
            db.UsoSistemaContadores.Add(new UsoSistemaContador { ClinicaId = item.ClinicaId, Dia = item.Dia, Chave = item.Chave, Total = item.Total });
        await db.SaveChangesAsync();
    }
}
