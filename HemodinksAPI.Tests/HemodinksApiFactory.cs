using HemodinksAPI.Infrastructure.Data;
using HemodinksAPI.Infrastructure.HostedServices;
using HemodinksAPI.Application.Services;
using HemodinksAPI.Application.Security;
using HemodinksAPI.Application.Utils;
using HemodinksAPI.Infrastructure.Seeders;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace HemodinksAPI.Tests;

internal sealed class HemodinksApiFactory : WebApplicationFactory<Program>
{
    private readonly Action<IServiceCollection>? _configureServices;

    public HemodinksApiFactory(Action<IServiceCollection>? configureServices = null)
    {
        _configureServices = configureServices;
        ConfigureEnvironment();
    }

    private static void ConfigureEnvironment()
    {
        Environment.SetEnvironmentVariable("ConnectionStrings__DefaultConnection", "Server=(localdb)\\MSSQLLocalDB;Database=HemodinksApiTests;Trusted_Connection=True;TrustServerCertificate=True");
        Environment.SetEnvironmentVariable("JwtSettings__SecretKey", "0123456789abcdef0123456789abcdef");
        Environment.SetEnvironmentVariable("JwtSettings__Issuer", "HemodinksAPI");
        Environment.SetEnvironmentVariable("JwtSettings__Audience", "HemodinksAPI");
        Environment.SetEnvironmentVariable("JwtSettings__ExpirationMinutes", "30");
        Environment.SetEnvironmentVariable("Cors__AllowedOrigins__0", "https://hemodinks.gestao-saude.tec.br");
        Environment.SetEnvironmentVariable("Cors__AllowedOrigins__1", "https://hemodinks-homologacao.gestao-saude.tec.br");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = "Server=(localdb)\\MSSQLLocalDB;Database=HemodinksApiTests;Trusted_Connection=True;TrustServerCertificate=True",
                ["JwtSettings:SecretKey"] = "0123456789abcdef0123456789abcdef",
                ["JwtSettings:Issuer"] = "HemodinksAPI",
                ["JwtSettings:Audience"] = "HemodinksAPI",
                ["JwtSettings:ExpirationMinutes"] = "30",
                ["Cors:AllowedOrigins:0"] = "https://hemodinks.gestao-saude.tec.br",
                ["Cors:AllowedOrigins:1"] = "https://hemodinks-homologacao.gestao-saude.tec.br",
                ["Cors:AllowedOrigins:2"] = "http://127.0.0.1:5184",
                ["ApiDocumentation:Enabled"] = "true",
                ["Database:RunMigrationsOnStartup"] = "true",
                ["Database:RunMaintenanceOnStartup"] = "true",
                ["Seed:CbhpmOnStartup"] = "true",
                ["Seed:UsersOnStartup"] = "true",
                ["Seed:InitialPassword"] = TestPasswords.Valid,
                ["Platform:SuperAdminEmails:0"] = "gmarcone@gmail.com"
            });
        });

        builder.ConfigureServices(services =>
        {
            var databaseName = $"HemodinksApiTests-{Guid.NewGuid():N}";
            var dbContextDescriptors = services
                .Where(descriptor =>
                    descriptor.ServiceType == typeof(AppDbContext)
                    || descriptor.ServiceType == typeof(DbContextOptions)
                    || descriptor.ServiceType == typeof(DbContextOptions<AppDbContext>)
                    || descriptor.ServiceType.FullName?.Contains("IDbContextOptionsConfiguration") == true)
                .ToList();

            foreach (var descriptor in dbContextDescriptors)
            {
                services.Remove(descriptor);
            }

            var eventWorkers = services.Where(descriptor =>
                descriptor.ServiceType == typeof(IHostedService)
                && (descriptor.ImplementationType == typeof(EventNotificationHostedService)
                    || descriptor.ImplementationType == typeof(EventEmailDeliveryHostedService))).ToList();

            foreach (var eventWorker in eventWorkers)
            {
                services.Remove(eventWorker);
            }

            var passwordResetSender = services.FirstOrDefault(descriptor =>
                descriptor.ServiceType == typeof(IPasswordResetNotificationSender));

            if (passwordResetSender != null)
            {
                services.Remove(passwordResetSender);
            }

            services.AddDbContext<AppDbContext>(options =>
                options.UseInMemoryDatabase(databaseName));
            services.AddScoped<HemodinksAPI.Application.Features.Clinics.IPublicClinicDirectory, TestingPublicClinicDirectory>();
            services.AddScoped<HemodinksAPI.Application.Data.IDatabaseReadinessProbe, TestingDatabaseReadinessProbe>();
            services.AddScoped<IPasswordResetNotificationSender, TestingPasswordResetNotificationSender>();
            // #475: o seed cria ~50 usuários com a mesma senha inicial e cada hash PBKDF2 (600 mil iterações) custa
            // ~90 ms; era mais da metade da subida de cada factory. Só o seed reaproveita o hash, calculado uma vez
            // por processo com o hasher real. Login, troca de senha e a verificação continuam com o hasher real.
            services.AddScoped(provider => new UserSeeder(
                provider.GetRequiredService<NewPasswordPolicy>(),
                new SeedPasswordHashCache(provider.GetRequiredService<IPasswordHasher>()),
                provider.GetRequiredService<IConfiguration>()));

            _configureServices?.Invoke(services);
        });
    }

    // Mesmo hash (e sal) para a mesma senha do seed em todas as factories do processo; só o UserSeeder usa.
    private sealed class SeedPasswordHashCache(IPasswordHasher inner) : IPasswordHasher
    {
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<string>> Hashes = new();

        public string HashPassword(string password) =>
            Hashes.GetOrAdd(password, value => new Lazy<string>(() => inner.HashPassword(value))).Value;

        public bool VerifyPassword(string password, string hash) => inner.VerifyPassword(password, hash);

        public PasswordVerificationResult VerifyPasswordWithRehash(string password, string hash) =>
            inner.VerifyPasswordWithRehash(password, hash);
    }

    private sealed class TestingPasswordResetNotificationSender : IPasswordResetNotificationSender
    {
        public Task<PasswordResetNotificationDispatchStatus> SendAsync(
            PasswordResetNotification notification,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(PasswordResetNotificationDispatchStatus.Sent);
        }
    }
}
