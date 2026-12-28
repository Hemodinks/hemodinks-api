using HemodinksAPI.Application.Security;
using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Authentication;
using HemodinksAPI.Application.Features.Licencas;
using HemodinksAPI.Application.Services;
using HemodinksAPI.Application.Storage;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Application.Utils;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Domain.Utils;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using HemodinksAPI.Domain.Exceptions;

namespace HemodinksAPI.Application.Features.Users.Commands;

/// <summary>
/// Handler para criar novo usuario.
/// </summary>
public class CreateUserCommandHandler : IRequestHandler<CreateUserCommand, CreateUserResponse>
{
    private readonly NewPasswordPolicy passwordPolicy;
    private readonly IUserFeatureDbContext _context;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IProfilePhotoStorage _profilePhotoStorage;
    private readonly IUserPatientSyncService _userPatientSyncService;
    private readonly LicencaOptions _licencaOptions;
    private readonly IClinicaContext _clinicaContext;
    private readonly ILogger<CreateUserCommandHandler> _logger;
    private readonly IPasswordResetNotificationSender? _passwordResetNotificationSender;
    private readonly HemodinksAPI.Application.Features.RegistrosEnvio.IRegistroEnvioWriter? _registrosEnvio;

    internal CreateUserCommandHandler(
        NewPasswordPolicy passwordPolicy,
        IUserFeatureDbContext context,
        IPasswordHasher passwordHasher,
        IProfilePhotoStorage profilePhotoStorage,
        IUserPatientSyncService userPatientSyncService,
        IOptions<LicencaOptions> licencaOptions,
        ILogger<CreateUserCommandHandler> logger,
        IPasswordResetNotificationSender? passwordResetNotificationSender = null)
        : this(
            passwordPolicy,
            context,
            passwordHasher,
            profilePhotoStorage,
            userPatientSyncService,
            licencaOptions,
            ClinicaContextFactory.CreateDefaultResolved(),
            logger,
            passwordResetNotificationSender)
    {
    }

    public CreateUserCommandHandler(
        NewPasswordPolicy passwordPolicy,
        IUserFeatureDbContext context,
        IPasswordHasher passwordHasher,
        IProfilePhotoStorage profilePhotoStorage,
        IUserPatientSyncService userPatientSyncService,
        IOptions<LicencaOptions> licencaOptions,
        IClinicaContext clinicaContext,
        ILogger<CreateUserCommandHandler> logger,
        IPasswordResetNotificationSender? passwordResetNotificationSender = null,
        HemodinksAPI.Application.Features.RegistrosEnvio.IRegistroEnvioWriter? registrosEnvio = null)
    {
        _registrosEnvio = registrosEnvio;
        _context = context;
        this.passwordPolicy = passwordPolicy;
        _passwordHasher = passwordHasher;
        _profilePhotoStorage = profilePhotoStorage;
        _userPatientSyncService = userPatientSyncService;
        _licencaOptions = licencaOptions.Value;
        _clinicaContext = clinicaContext;
        _logger = logger;
        _passwordResetNotificationSender = passwordResetNotificationSender;
    }

    public async Task<CreateUserResponse> Handle(CreateUserCommand request, CancellationToken cancellationToken)
    {
        var clinicaId = _clinicaContext.GetRequiredClinicaId();
        // E-mail é opcional: sem ele, o cadastro recebe um endereço interno único e não há convite.
        var email = string.IsNullOrWhiteSpace(request.Email) ? TechnicalEmail.CreateForUser() : request.Email.Trim();
        _logger.LogInformation(
            "Criando novo usuario: {MaskedEmail}",
            HemodinksAPI.Application.Security.SensitiveDataMasking.MaskEmail(email));

        var existingUser = await _context.Users
            .FirstOrDefaultAsync(u => u.Email == email, cancellationToken);

        // Login de equipe, mesmo inativo, nunca vira o cadastro de uma pessoa.
        if (existingUser?.Ativo == true || existingUser?.PerfilId == Perfil.EquipeId)
        {
            throw new BusinessRuleException("Email ja cadastrado");
        }

        // Reaproveitar cadastro inativo sobrescreve perfil, nome e senha e reativa a identidade global:
        // mesma regra da edição, só outro SuperAdministrador pode fazer isso com quem é SuperAdministrador.
        if (existingUser != null
            && await SuperAdministradorProtection.IsProtectedFromAsync(_context, existingUser, request.CurrentUser, cancellationToken))
        {
            throw new UnauthorizedAccessException("Somente outro SuperAdministrador pode reativar este cadastro");
        }

        await GlobalIdentityService.EnsureNotTeamLoginOfAnotherClinicAsync(_context, email, clinicaId, cancellationToken);

        var cpf = UserProfileRules.NormalizeCpf(request.Cpf);
        if (cpf != null)
        {
            var cpfAlreadyExists = await _context.Users
                .WhereCpfMatches(_context, cpf)
                .AnyAsync(u => u.Id != (existingUser == null ? 0 : existingUser.Id), cancellationToken);

            if (cpfAlreadyExists)
            {
                throw new BusinessRuleException("CPF ja cadastrado");
            }
        }

        var perfilId = UserProfileRules.NormalizePerfilId(request.PerfilId);
        UserProfileRules.EnsureAssignablePerfilId(perfilId, request.CurrentUser);
        var perfil = await _context.Perfis
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == perfilId, cancellationToken);

        if (perfil == null)
        {
            throw new BusinessRuleException("Perfil invalido");
        }

        var medicalRegistration = UserProfileRules.NormalizeAndValidateMedicalRegistration(request.Crm, request.CrmUf, perfilId);
        var fotoPerfil = await _profilePhotoStorage.SaveAsync(
            request.FotoPerfil,
            existingUser?.FotoPerfil,
            cancellationToken);
        var temporaryPassword = TemporaryPasswordGenerator.Generate();
        passwordPolicy.Validate(temporaryPassword);
        var now = DateTime.UtcNow;
        var user = existingUser ?? new User
        {
            ClinicaId = clinicaId,
            DataCadastro = now
        };

        user.Nome = request.Nome;
        user.Email = email;
        user.Telefone = request.Telefone?.Trim() ?? string.Empty;
        user.Cpf = cpf;
        user.Crm = medicalRegistration.Crm;
        user.CrmUf = medicalRegistration.CrmUf;
        user.FotoPerfil = fotoPerfil;
        user.Senha = _passwordHasher.HashPassword(temporaryPassword);
        user.DataNascimento = request.DataNascimento;
        user.DataAtualizacao = existingUser == null ? null : now;
        user.Ativo = true;
        user.PrecisaTrocarSenha = true;
        user.PerfilId = perfilId;

        if (existingUser == null)
        {
            _context.Users.Add(user);
        }

        await _context.SaveChangesAsync(cancellationToken);
        await GlobalIdentityService.EnsureForUserAsync(_context, user, cancellationToken);

        if (user.PerfilId == Perfil.MedicosId
            && !await _context.Licencas.AnyAsync(item => item.UserId == user.Id, cancellationToken))
        {
            _context.Licencas.Add(new Licenca
            {
                ClinicaId = clinicaId,
                UserId = user.Id,
                Plano = LicencaPlanos.Trial,
                Status = LicencaStatus.Ativa,
                DataInicioTrial = now,
                DataFimTrial = now.AddDays(Math.Max(1, _licencaOptions.TrialDays)),
                DataCadastro = now
            });
        }

        await _userPatientSyncService.EnsurePacienteForUserAsync(user, cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);
        var invitationSent = await FirstAccessInvitation.TrySendAsync(
            _context,
            _passwordResetNotificationSender,
            user,
            _logger,
            cancellationToken,
            _registrosEnvio,
            request.CurrentUser?.Id);

        _logger.LogInformation("Usuario criado com sucesso. ID: {UserId}", user.Id);

        return new CreateUserResponse
        {
            Id = user.Id,
            Nome = user.Nome,
            Email = user.Email,
            Telefone = user.Telefone,
            Cpf = user.Cpf,
            Crm = user.Crm,
            CrmUf = user.CrmUf,
            FotoPerfil = user.FotoPerfil,
            DataCadastro = user.DataCadastro,
            DataAtualizacao = user.DataAtualizacao,
            DataNascimento = user.DataNascimento,
            Ativo = user.Ativo,
            PrecisaTrocarSenha = user.PrecisaTrocarSenha,
            PerfilId = user.PerfilId,
            PerfilNome = perfil.Nome,
            ConvitePrimeiroAcessoEnviado = invitationSent
        };
    }
}
