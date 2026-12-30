using HemodinksAPI.Application;
using HemodinksAPI.Application.Async;
using HemodinksAPI.Application.Features.Cbhpm;
using HemodinksAPI.Application.Features.ConfiguracoesSistema;
using HemodinksAPI.Application.Features.Sessions;
using HemodinksAPI.Application.Features.Clinics;
using HemodinksAPI.Application.Features.Clinics.Platform;
using HemodinksAPI.Application.Features.Financeiro;
using HemodinksAPI.Application.Features.Teams;
using HemodinksAPI.Application.Services;
using HemodinksAPI.Application.Utils;
using HemodinksAPI.Infrastructure.Data.Repositories;
using HemodinksAPI.Infrastructure.HostedServices;
using HemodinksAPI.Infrastructure.PasswordReset;
using HemodinksAPI.Application.Idempotency;
using HemodinksAPI.Application.Auditing;
using HemodinksAPI.Application.Authentication;
using HemodinksAPI.Infrastructure.Authentication;
using HemodinksAPI.Infrastructure.Data;
using HemodinksAPI.Infrastructure.Queues;
using HemodinksAPI.Infrastructure.Seeders;
using HemodinksAPI.Infrastructure.Services;
using HemodinksAPI.Infrastructure.Utils;

namespace HemodinksAPI.Api;

public static partial class ApiServiceCollectionExtensions
{
    public static IServiceCollection AddApplicationServices(
        this IServiceCollection services,
        IConfiguration configuration,
        IWebHostEnvironment environment)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddOptions<LoginAccountProtectionOptions>()
            .Bind(configuration.GetSection(LoginAccountProtectionOptions.SectionName))
            .Validate(options => options.MaximumFailedAttempts is >= 3 and <= 20,
                "LoginProtection:MaximumFailedAttempts deve estar entre 3 e 20.")
            .Validate(options => options.AttemptWindowMinutes is >= 1 and <= 1440,
                "LoginProtection:AttemptWindowMinutes deve estar entre 1 e 1440.")
            .Validate(options => options.LockoutMinutes is >= 1 and <= 1440,
                "LoginProtection:LockoutMinutes deve estar entre 1 e 1440.")
            .ValidateOnStart();
        services.AddScoped<ILoginAccountProtection, EfLoginAccountProtection>();
        services.AddSingleton<HemodinksAPI.Application.Security.ICompromisedPasswordLookup, HemodinksAPI.Infrastructure.Security.LocalCompromisedPasswordLookup>();
        services.AddSingleton<HemodinksAPI.Application.Security.NewPasswordPolicy>();
        services.AddOptions<HemodinksAPI.Application.Features.Users.Commands.SensitiveIdentityOptions>()
            .Bind(configuration.GetSection("SensitiveIdentity"))
            .Validate(x => x.EmailConfirmationMinutes is >= 1 and <= 15, "Email confirmation lifetime must be between 1 and 15 minutes.").ValidateOnStart();
        services.AddScoped<HemodinksAPI.Application.Features.Users.Commands.SensitiveIdentityService>();
        services.AddScoped<IEmailChangeNotificationSender>(p => p.GetRequiredService<SmtpPasswordResetNotificationSender>());
        services.AddScoped<SmtpPasswordResetNotificationSender>();
        services.AddScoped<IPasswordHasher, PasswordHasher>();
        services.AddScoped<IPinHasher, PinHasher>();
        services.AddScoped<HemodinksAPI.Application.Features.Users.Commands.TemporaryAccessService>();
        services.AddScoped<IConfiguracaoSistemaRepository, ConfiguracaoSistemaRepository>();
        services.AddScoped<IUserPatientSyncService, UserPatientSyncService>();
        services.Configure<EmailOptions>(configuration.GetSection("Email"));
        services.Configure<FrontendOptions>(configuration.GetSection("Frontend"));
        services.ConfigureAsyncQueueOptions(configuration);
        services.AddAsyncQueueServices(configuration);

        services.AddMemoryCache();
        services.AddScoped<ICbhpmCache, CbhpmCache>();
        services.AddScoped<UserSeeder>();
        services.AddScoped<CbhpmSeeder>();
        services.AddScoped<RequestIdempotencyService>();
        services.AddScoped<IIdempotencyRequestStore, EfIdempotencyRequestStore>();
        services.AddScoped<IPlatformAuditWriter, EfPlatformAuditWriter>();
        services.AddScoped<PlatformAuditService>();
        services.AddScoped<IClinicAuditWriter, EfClinicAuditWriter>();
        services.AddScoped<IClinicAuditRecorder, ClinicAuditRecorder>();
        // Log de envios (Opções → Envios): gravação que nunca lança e retenção de 90 dias sem job que acorde o banco.
        services.AddSingleton<HemodinksAPI.Application.Features.RegistrosEnvio.RegistroEnvioRetencao>();
        services.AddScoped<HemodinksAPI.Application.Features.RegistrosEnvio.IRegistroEnvioWriter, EfRegistroEnvioWriter>();
        // #150 MFA: o segredo TOTP usa o mesmo provider de Data Protection do CPF (subproposito proprio).
        services.AddSingleton<HemodinksAPI.Application.Features.Users.Mfa.IMfaSecretProtector>(provider =>
            provider.GetRequiredService<HemodinksAPI.Application.Security.ICpfProtector>() as HemodinksAPI.Application.Features.Users.Mfa.IMfaSecretProtector
            ?? throw new InvalidOperationException("O protetor de dados configurado nao suporta segredos de MFA."));
        services.AddScoped<HemodinksAPI.Application.Features.Users.Mfa.MfaService>();
        // Retencao da trilha de pacientes (#368): desligada sem AuditoriaClinica:RetencaoDias positivo.
        var clinicAuditRetentionDays = configuration.GetValue<int?>("AuditoriaClinica:RetencaoDias") ?? 0;
        if (clinicAuditRetentionDays > 0)
        {
            services.AddSingleton(new ClinicAuditRetentionOptions(clinicAuditRetentionDays,
                TimeSpan.FromHours(Math.Max(1, configuration.GetValue<int?>("AuditoriaClinica:IntervaloHoras") ?? 24))));
            services.AddHostedService<ClinicAuditRetentionHostedService>();
        }
        services.AddScoped<PlatformAuditRecorder>();
        services.AddScoped<ClinicaPlatformRequestHandler>();
        services.AddScoped<ClinicaPlatformTeamRequestHandler>();
        services.AddScoped<PlatformActiveSessionsQueryHandler>();
        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<IEventReminderProcessor, EventReminderProcessor>();
        services.AddScoped<HemodinksAPI.Application.Data.IEventEmailFeatureDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.Configure<EventEmailFunctionOptions>(options =>
        {
            var eventUrl = configuration["EventEmailFunctions:BaseUrl"]?.Trim();
            var eventKey = configuration["EventEmailFunctions:FunctionKey"]?.Trim();
            // Blank dedicated settings reuse the working recovery Function as a pair.
            // A partial override must never send its other service's key to a new host.
            var hasDedicatedConfiguration = !string.IsNullOrWhiteSpace(eventUrl)
                || !string.IsNullOrWhiteSpace(eventKey);
            options.BaseUrl = hasDedicatedConfiguration ? eventUrl : configuration["PasswordResetFunctions:BaseUrl"]?.Trim();
            options.FunctionKey = hasDedicatedConfiguration ? eventKey : configuration["PasswordResetFunctions:FunctionKey"]?.Trim();
        });
        services.AddHttpClient(nameof(FunctionEventEmailSender), client => client.Timeout = TimeSpan.FromSeconds(50))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RedactLoggedHeaders(["x-functions-key"]);
        services.AddScoped<FunctionEventEmailSender>();
        services.AddScoped<SmtpEventEmailSender>();
        services.AddScoped<IEventEmailSender>(provider =>
        {
            var options = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<EventEmailFunctionOptions>>().Value;
            return !string.IsNullOrWhiteSpace(options.BaseUrl) || !string.IsNullOrWhiteSpace(options.FunctionKey)
                ? provider.GetRequiredService<FunctionEventEmailSender>()
                : provider.GetRequiredService<SmtpEventEmailSender>();
        });
        services.AddScoped<EventEmailDeliveryProcessor>();
        // #460: Web Push da agenda (sem conteúdo, VAPID). Sem Push:VapidPublicKey/VapidPrivateKey/Subject fica desligado.
        services.Configure<PushOptions>(configuration.GetSection(PushOptions.SectionName));
        services.AddHttpClient(VapidWebPushSender.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(5))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            .RedactLoggedHeaders(["Authorization"]);
        services.AddSingleton<HemodinksAPI.Application.Features.Push.IWebPushSender, VapidWebPushSender>();
        services.AddScoped<HemodinksAPI.Application.Features.Push.IAgendaPushNotifier, HemodinksAPI.Application.Features.Push.AgendaPushNotifier>();
        services.AddScoped<HemodinksAPI.Application.Features.Push.PushSubscriptionService>();
        services.AddScoped<HemodinksAPI.Application.Features.UsoSistema.UsoSistemaService>();
        services.AddSingleton<HemodinksAPI.Application.Features.UsoSistema.UsoSistemaRetencao>();
        services.AddScoped<HemodinksAPI.Application.Features.UsoSistema.UsoSistemaPlatformQuery>();
        // "Deixe sua mensagem": email com anexos pelo mesmo SMTP e notificação de plataforma aos SuperAdmins.
        services.AddScoped<HemodinksAPI.Application.Data.ISupportDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<HemodinksAPI.Application.Features.Support.ISupportAttachmentValidator, SupportAttachmentValidator>();
        services.AddScoped<HemodinksAPI.Application.Features.Support.ISupportEmailSender, SmtpSupportEmailSender>();
        // Clima do Painel: INMET/IBGE públicos, sem chave. O INMET recusa clientes sem User-Agent próprio
        // (ex.: o padrão do curl); "HemoDinks/1.0" identifica o sistema sem dado de usuário ou clínica.
        services.AddHttpClient(InmetClimaProvider.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(8);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("HemoDinks/1.0");
        });
        services.AddSingleton<HemodinksAPI.Application.Features.Clima.IClimaProvider, InmetClimaProvider>();
        // Condição atual: estação do INMET (só com Clima:InmetToken) ou METAR do aeroporto pela NOAA (sem chave).
        // O token vai no caminho da URL: este client não registra log nenhum (nem "Start processing HTTP request <uri>").
        services.Configure<ClimaOptions>(configuration.GetSection(ClimaOptions.SectionName));
        services.AddHttpClient(CondicaoAtualClimaProvider.HttpClientInmetEstacoes, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(8);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("HemoDinks/1.0");
        }).RemoveAllLoggers();
        services.AddSingleton<HemodinksAPI.Application.Features.Clima.ICondicaoAtualClimaProvider, CondicaoAtualClimaProvider>();
        // Notícias de saúde do Painel: feeds públicos (Agência Brasil, Ministério da Saúde), sem chave nem custo.
        services.AddHttpClient(NoticiasSaudeProvider.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(8);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("HemoDinks/1.0");
        });
        services.AddSingleton<HemodinksAPI.Application.Features.Noticias.INoticiasSaudeProvider>(provider => new NoticiasSaudeProvider(
            provider.GetRequiredService<IHttpClientFactory>(),
            NoticiasSaudeProvider.CriarCache(),
            provider.GetRequiredService<ILogger<NoticiasSaudeProvider>>()));
        services.Configure<HemodinksAPI.Application.Features.Support.SupportOptions>(options =>
        {
            var toEmail = configuration["Support:ToEmail"]?.Trim();
            if (!string.IsNullOrWhiteSpace(toEmail)) options.ToEmail = toEmail;
            options.PlatformNotificationEmails = configuration.GetSection("Platform:SuperAdminEmails").Get<List<string>>() ?? [];
        });
        services.AddSingleton<RequestActivitySignal>();
        services.AddSingleton(new EventEmailPollingOptions(
            configuration.GetValue<bool?>("EventEmails:PollOnlyAfterAuthenticatedRequest") ?? true,
            TimeSpan.FromMinutes(Math.Max(1, configuration.GetValue<int?>("EventEmails:ActivityWindowMinutes") ?? 15))));
        if (configuration.GetValue<bool?>("EventEmails:RunHostedProcessor") ?? true)
            services.AddHostedService<EventEmailDeliveryHostedService>();
        // Resumo agregado de sessoes para o New Relic; ligado pelo deploy apenas com o agente ativo.
        if (configuration.GetValue<bool?>("ActiveSessionsSnapshot:Enabled") ?? false)
        {
            services.AddSingleton(new ActiveSessionsSnapshotOptions(
                TimeSpan.FromMinutes(Math.Max(1, configuration.GetValue<int?>("ActiveSessionsSnapshot:IntervalMinutes") ?? 5)),
                TimeSpan.FromMinutes(Math.Max(1, configuration.GetValue<int?>("ActiveSessionsSnapshot:ActivityWindowMinutes") ?? 30))));
            services.AddHostedService<ActiveSessionsSnapshotHostedService>();
        }
        services.AddScoped<SessionUseCases>();
        services.AddScoped<IAuthenticationSessionStore, EfAuthenticationSessionStore>();
        services.AddScoped<PublicClinicQueries>();
        services.AddScoped<FinanceiroFileUseCases>();
        services.AddScoped<TeamUseCases>();
        var runEventReminderProcessor = configuration.GetValue<bool?>("EventReminders:RunHostedProcessor")
            ?? !environment.IsProduction();
        if (runEventReminderProcessor)
        {
            services.AddHostedService<EventNotificationHostedService>();
        }
        services.AddApplicationLayer();

        return services;
    }

    private static void ConfigureAsyncQueueOptions(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<AsyncQueueOptions>(options =>
        {
            configuration.GetSection("AsyncQueues").Bind(options);
            options.Enabled = configuration.GetValue<bool>("AsyncQueues:Enabled");
            options.PasswordResetEnabled = ResolveAsyncQueueFeatureEnabled(
                configuration,
                "AsyncQueues:PasswordResetEnabled",
                options.Enabled);
            options.FileExportEnabled = ResolveAsyncQueueFeatureEnabled(
                configuration,
                "AsyncQueues:FileExportEnabled",
                options.Enabled);
            options.ConnectionString = configuration["AsyncQueues:ConnectionString"]
                ?? configuration["AzureStorage:ConnectionString"];
        });
    }

    private static void AddAsyncQueueServices(this IServiceCollection services, IConfiguration configuration)
    {
        var asyncQueuesEnabled = configuration.GetValue<bool>("AsyncQueues:Enabled");
        var passwordResetQueueEnabled = ResolveAsyncQueueFeatureEnabled(
            configuration,
            "AsyncQueues:PasswordResetEnabled",
            asyncQueuesEnabled);
        var fileExportQueueEnabled = ResolveAsyncQueueFeatureEnabled(
            configuration,
            "AsyncQueues:FileExportEnabled",
            asyncQueuesEnabled);

        if (passwordResetQueueEnabled || fileExportQueueEnabled)
        {
            services.AddSingleton<IAsyncQueuePublisher, AzureStorageQueuePublisher>();
        }

        if (fileExportQueueEnabled)
        {
            services.AddScoped<IFileExportQueue, AzureFileExportQueue>();
        }
        else
        {
            services.AddScoped<IFileExportQueue, DisabledFileExportQueue>();
        }

        if (HasValidPasswordResetFunctionConfiguration(configuration))
        {
            services.Configure<PasswordResetFunctionOptions>(configuration.GetSection("PasswordResetFunctions"));
            services.AddHttpClient(nameof(PasswordResetFunctionClient));
            services.AddSingleton<PasswordResetFunctionClient>();
            services.AddScoped<IPasswordResetNotificationTransport, FunctionBackedPasswordResetNotificationSender>();
        }

        if (passwordResetQueueEnabled)
        {
            services.AddScoped<IPasswordResetNotificationTransport, AzureQueuePasswordResetNotificationSender>();
        }

        services.AddScoped<IPasswordResetNotificationTransport, SmtpPasswordResetNotificationSender>();
        services.AddScoped<IPasswordResetNotificationSender, FallbackPasswordResetNotificationSender>();
    }

    private static bool ResolveAsyncQueueFeatureEnabled(
        IConfiguration configuration,
        string featureKey,
        bool fallbackValue)
    {
        return configuration.GetValue<bool?>(featureKey) ?? fallbackValue;
    }

    private static bool HasValidPasswordResetFunctionConfiguration(IConfiguration configuration)
    {
        var baseUrl = configuration["PasswordResetFunctions:BaseUrl"];
        var functionKey = configuration["PasswordResetFunctions:FunctionKey"];

        return HasValidAbsoluteHttpUrl(baseUrl)
            && !string.IsNullOrWhiteSpace(functionKey);
    }

    private static bool HasValidAbsoluteHttpUrl(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return false;
        }

        var normalizedBaseUrl = baseUrl.Trim().TrimEnd('/');
        normalizedBaseUrl = normalizedBaseUrl.EndsWith("/api", StringComparison.OrdinalIgnoreCase)
            ? $"{normalizedBaseUrl}/"
            : $"{normalizedBaseUrl}/api/";

        return Uri.TryCreate(normalizedBaseUrl, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }
}
