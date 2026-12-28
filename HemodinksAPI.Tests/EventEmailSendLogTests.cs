using HemodinksAPI.Application.Features.Events;
using HemodinksAPI.Application.Features.RegistrosEnvio;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace HemodinksAPI.Tests;

// Log de envios no worker de e-mail da agenda: um registro no estado final, na clínica da entrega, sem conteúdo do evento.
public sealed partial class EventEmailNotificationTests
{
    [Fact]
    public async Task Worker_RecordsFinalDeliveryInDeliveryClinic_WithoutEventContent_AndDetachesRecord()
    {
        await using var db = CreateDb();
        var (actor, ev, recipient) = await Seed(db);
        await Handler(db).Handle(new QueueEventEmailNotificationCommand(ev.Id, actor), default);
        var processor = new EventEmailDeliveryProcessor(db, new FakeSender(), NullLogger<EventEmailDeliveryProcessor>.Instance,
            new RegistroEnvioRetencao());

        Assert.Equal(1, await processor.ProcessAsync(default));

        var row = Assert.Single(await db.RegistrosEnvio.AsNoTracking().ToListAsync());
        Assert.Equal((1, RegistroEnvioCanais.Email, RegistroEnvioTipos.EventoAgenda, RegistroEnvioStatus.Enviado),
            (row.ClinicaId, row.Canal, row.Tipo, row.Status));
        Assert.Equal((actor.Id, recipient.Id, recipient.Email.ToLowerInvariant()),
            (row.RemetenteUsuarioId, row.DestinatarioUsuarioId, row.DestinatarioEmail?.ToLowerInvariant()));
        Assert.Equal(recipient.Nome, row.DestinatarioNome);
        Assert.NotNull(row.EnviadoEmUtc);
        foreach (var value in new[] { row.RemetenteNome, row.DestinatarioNome, row.DestinatarioEmail })
            Assert.DoesNotContain(ev.Title, value ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain(db.ChangeTracker.Entries<RegistroEnvio>(), entry => entry.State != EntityState.Detached);

        // Nova execução sem pendências não duplica o registro.
        Assert.Equal(0, await processor.ProcessAsync(default));
        Assert.Single(await db.RegistrosEnvio.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Worker_PurgesOnlyDeliveryClinicRecordsOlderThan90Days()
    {
        await using var db = CreateDb();
        db.Clinicas.Add(new Clinica { Id = 2, Nome = "Beta", Slug = "beta", Ativa = true });
        await db.SaveChangesAsync();
        var old = DateTime.UtcNow.AddDays(-(RegistroEnvioRetencao.Dias + 1));
        db.RegistrosEnvio.AddRange(
            new RegistroEnvio { ClinicaId = 1, Canal = "email", Tipo = "suporte", Status = "enviado", DestinatarioEmail = "a@x.com", CriadoEmUtc = old },
            new RegistroEnvio { ClinicaId = 2, Canal = "email", Tipo = "suporte", Status = "enviado", DestinatarioEmail = "b@x.com", CriadoEmUtc = old });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var (actor, ev, _) = await Seed(db);
        await Handler(db).Handle(new QueueEventEmailNotificationCommand(ev.Id, actor), default);

        await new EventEmailDeliveryProcessor(db, new FakeSender(), NullLogger<EventEmailDeliveryProcessor>.Instance,
            new RegistroEnvioRetencao()).ProcessAsync(default);

        var rows = await db.RegistrosEnvio.AsNoTracking().ToListAsync();
        Assert.DoesNotContain(rows, row => row.DestinatarioEmail == "a@x.com");
        Assert.Contains(rows, row => row.DestinatarioEmail == "b@x.com");
        Assert.Contains(rows, row => row.Tipo == RegistroEnvioTipos.EventoAgenda);
    }
}
