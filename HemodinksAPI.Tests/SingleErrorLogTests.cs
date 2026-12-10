using System.Collections.Concurrent;
using HemodinksAPI.Api;
using HemodinksAPI.Application.Features.Cbhpm;
using HemodinksAPI.Application.Features.Pacientes.Commands;
using HemodinksAPI.Application.Features.Users.Queries;
using HemodinksAPI.Application.Storage;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HemodinksAPI.Tests;

// #507: o handler nao loga e relanca; so o tratador global registra a falha, uma vez.
public sealed class SingleErrorLogTests
{
    [Fact]
    public async Task Forced_handler_failure_produces_a_single_error_log_record()
    {
        var logs = new CapturingLoggerProvider();
        using var loggerFactory = CreateLoggerFactory(logs);
        var context = CreateContext(loggerFactory);
        await context.DisposeAsync(); // falha forcada: contexto descartado gera excecao inesperada (500)
        var handler = new GetUserByIdQueryHandler(context, loggerFactory.CreateLogger<GetUserByIdQueryHandler>());

        var status = await InvokeThroughGlobalHandlerAsync(loggerFactory,
            () => handler.Handle(new GetUserByIdQuery(1), CancellationToken.None));

        Assert.Equal(StatusCodes.Status500InternalServerError, status);
        var withException = Assert.Single(logs.Entries, entry => entry.Exception != null);
        Assert.Equal(typeof(ApiExceptionHandlingMiddleware).FullName, withException.Category);
        Assert.Equal(LogLevel.Error, withException.Level);
        Assert.IsType<ObjectDisposedException>(withException.Exception);
        Assert.Single(logs.Entries, entry => entry.Level >= LogLevel.Error);
    }

    [Fact]
    public async Task Expected_handler_failure_produces_a_single_warning_and_no_error()
    {
        var logs = new CapturingLoggerProvider();
        using var loggerFactory = CreateLoggerFactory(logs);
        await using var context = CreateContext(loggerFactory);
        var handler = new UpdatePacienteCommandHandler(
            context,
            new CbhpmCache(context, new MemoryCache(new MemoryCacheOptions()), loggerFactory.CreateLogger<CbhpmCache>()),
            new UnusedProfilePhotoStorage());

        var status = await InvokeThroughGlobalHandlerAsync(loggerFactory, () => handler.Handle(
            new UpdatePacienteCommand { Id = 404, NomePaciente = "Paciente", CurrentPerfilId = Perfil.AdministradorId },
            CancellationToken.None));

        Assert.Equal(StatusCodes.Status404NotFound, status);
        var withException = Assert.Single(logs.Entries, entry => entry.Exception != null);
        Assert.Equal(typeof(ApiExceptionHandlingMiddleware).FullName, withException.Category);
        Assert.Equal(LogLevel.Warning, withException.Level);
        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Error);
    }

    private static ILoggerFactory CreateLoggerFactory(CapturingLoggerProvider logs) =>
        LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));

    private static AppDbContext CreateContext(ILoggerFactory loggerFactory) => new(
        new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .UseLoggerFactory(loggerFactory)
            .Options,
        ClinicaContextFactory.CreateDefaultResolved(),
        TestCpfProtection.Instance);

    private static async Task<int> InvokeThroughGlobalHandlerAsync(ILoggerFactory loggerFactory, Func<Task> handle)
    {
        var middleware = new ApiExceptionHandlingMiddleware(
            async _ => await handle(),
            loggerFactory.CreateLogger<ApiExceptionHandlingMiddleware>());
        var httpContext = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider(),
            Response = { Body = new MemoryStream() }
        };

        await middleware.InvokeAsync(httpContext);
        return httpContext.Response.StatusCode;
    }

    private sealed class UnusedProfilePhotoStorage : IProfilePhotoStorage
    {
        public Task<string?> SaveAsync(string? fotoPerfil, string? currentFotoPerfil, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ProfilePhotoFile?> GetAsync(string? fotoPerfil, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task DeleteAsync(string? fotoPerfil, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed record LogEntry(string Category, LogLevel Level, Exception? Exception);

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<LogEntry> Entries { get; } = new();

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, Entries);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(string category, ConcurrentQueue<LogEntry> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) => entries.Enqueue(new LogEntry(category, logLevel, exception));
        }
    }
}
