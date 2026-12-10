using System.Collections.Concurrent;
using HemodinksAPI.Api;
using HemodinksAPI.Application.Features.Users.Queries;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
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
        using var loggerFactory = LoggerFactory.Create(builder => builder
            .SetMinimumLevel(LogLevel.Trace)
            .AddProvider(logs));

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .UseLoggerFactory(loggerFactory)
            .Options;
        var context = new AppDbContext(options, ClinicaContextFactory.CreatePlatform(), TestCpfProtection.Instance);
        await context.DisposeAsync(); // falha forcada: contexto descartado gera excecao inesperada (500)

        var handler = new GetUserByIdQueryHandler(context, loggerFactory.CreateLogger<GetUserByIdQueryHandler>());
        var middleware = new ApiExceptionHandlingMiddleware(
            _ => handler.Handle(new GetUserByIdQuery(1), CancellationToken.None),
            loggerFactory.CreateLogger<ApiExceptionHandlingMiddleware>());
        var httpContext = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider(),
            Response = { Body = new MemoryStream() }
        };

        await middleware.InvokeAsync(httpContext);

        Assert.Equal(StatusCodes.Status500InternalServerError, httpContext.Response.StatusCode);
        var withException = Assert.Single(logs.Entries, entry => entry.Exception != null);
        Assert.Equal(typeof(ApiExceptionHandlingMiddleware).FullName, withException.Category);
        Assert.Equal(LogLevel.Error, withException.Level);
        Assert.IsType<ObjectDisposedException>(withException.Exception);
        Assert.Single(logs.Entries, entry => entry.Level >= LogLevel.Error);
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
