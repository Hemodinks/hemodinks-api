using HemodinksAPI.Application.Security;
using HemodinksAPI.Application.Data;
using HemodinksAPI.Application.Authentication;
using HemodinksAPI.Application.Features.Cbhpm;
using HemodinksAPI.Application.Features.Faturamentos;
using HemodinksAPI.Application.Features.Pacientes.Queries;
using HemodinksAPI.Application.Features.Users.Commands;
using HemodinksAPI.Application.Services;
using HemodinksAPI.Application.Storage;
using HemodinksAPI.Application.Tenancy;
using HemodinksAPI.Application.Utils;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Domain.Utils;
using MediatR;

namespace HemodinksAPI.Application.Features.Pacientes.Commands;

public class CreatePacienteCommandHandler : IRequestHandler<CreatePacienteCommand, PacienteDto>
{
    private readonly NewPasswordPolicy passwordPolicy;
    private readonly IPatientFeatureDbContext _context;
    private readonly ICbhpmCache _cbhpmCache;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IProfilePhotoStorage _profilePhotoStorage;
    private readonly IClinicaContext _clinicaContext;
    private readonly ILogger<CreatePacienteCommandHandler> _logger;
    private readonly IPasswordResetNotificationSender? _passwordResetNotificationSender;
    private readonly HemodinksAPI.Application.Features.RegistrosEnvio.IRegistroEnvioWriter? _registrosEnvio;

    internal CreatePacienteCommandHandler(
        NewPasswordPolicy passwordPolicy,
        IPatientFeatureDbContext context,
        ICbhpmCache cbhpmCache,
        IPasswordHasher passwordHasher,
        IProfilePhotoStorage profilePhotoStorage,
        ILogger<CreatePacienteCommandHandler> logger,
        IPasswordResetNotificationSender? passwordResetNotificationSender = null)
        : this(
            passwordPolicy,
            context,
            cbhpmCache,
            passwordHasher,
            profilePhotoStorage,
            ClinicaContextFactory.CreateDefaultResolved(),
            logger,
            passwordResetNotificationSender)
    {
    }

    public CreatePacienteCommandHandler(
        NewPasswordPolicy passwordPolicy,
        IPatientFeatureDbContext context,
        ICbhpmCache cbhpmCache,
        IPasswordHasher passwordHasher,
        IProfilePhotoStorage profilePhotoStorage,
        IClinicaContext clinicaContext,
        ILogger<CreatePacienteCommandHandler> logger,
        IPasswordResetNotificationSender? passwordResetNotificationSender = null,
        HemodinksAPI.Application.Features.RegistrosEnvio.IRegistroEnvioWriter? registrosEnvio = null)
    {
        _registrosEnvio = registrosEnvio;
        _context = context;
        _cbhpmCache = cbhpmCache;
        this.passwordPolicy = passwordPolicy;
        _passwordHasher = passwordHasher;
        _profilePhotoStorage = profilePhotoStorage;
        _clinicaContext = clinicaContext;
        _logger = logger;
        _passwordResetNotificationSender = passwordResetNotificationSender;
    }

    public async Task<PacienteDto> Handle(CreatePacienteCommand request, CancellationToken cancellationToken)
    {
        var clinicaId = _clinicaContext.GetRequiredClinicaId();
        if (!PacienteCommandAccess.CanCreate(request.CurrentPerfilId))
        {
            throw new UnauthorizedAccessException("Sem permissao para criar paciente");
        }

        PacienteRules.ValidateNome(request.NomePaciente);
        TipoCirurgiaRules.Validate(request.TipoCirurgia);
        var diagnostico = PacienteRules.TrimAndValidateOptional(request.Diagnostico, 100, "Diagnostico excede 100 caracteres");
        var tratamentoMedico = PacienteRules.TrimAndValidateOptional(request.TratamentoMedico, 100, "Tratamento medico excede 100 caracteres");
        var cpf = await PacienteRules.NormalizeAndValidateCpfAsync(_context, request.Cpf, null, cancellationToken);
        var email = await PacienteRules.ResolveEmailAsync(_context, request.Email, null, cancellationToken);
        await GlobalIdentityService.EnsureNotTeamLoginOfAnotherClinicAsync(_context, email, clinicaId, cancellationToken);
        var telefone = PacienteRules.ResolveTelefone(request.Telefone);
        await PacienteRules.EnsureExigenciasDaClinicaAsync(_context, request.OpmeFornecedorId, request.OpmeFornecedor,
            temDocumento: false, request.ArquivosPendentes, cancellationToken);
        var fotoPerfil = await _profilePhotoStorage.SaveAsync(request.FotoPerfil, null, cancellationToken);
        var medico = await PacienteRules.ResolveOptionalMedicoAsync(
            _context,
            request.CurrentPerfilId,
            request.CurrentUserId,
            request.CurrentEquipeId,
            request.MedicoUserId,
            request.Medico,
            cancellationToken);
        var medicoAuxiliar1 = await PacienteRules.ResolveOptionalMedicoAsync(
            _context,
            request.CurrentPerfilId,
            request.CurrentUserId,
            request.CurrentEquipeId,
            request.MedicoAuxiliar1UserId,
            request.MedicoAuxiliar1,
            cancellationToken);
        var medicoAuxiliar2 = await PacienteRules.ResolveOptionalMedicoAsync(
            _context,
            request.CurrentPerfilId,
            request.CurrentUserId,
            request.CurrentEquipeId,
            request.MedicoAuxiliar2UserId,
            request.MedicoAuxiliar2,
            cancellationToken);
        HemodinksAPI.Domain.Services.SurgicalTeamRules.Validate(medico.UserId, medicoAuxiliar1.UserId, medicoAuxiliar2.UserId);
        var hospital = request.HospitalId.HasValue || !string.IsNullOrWhiteSpace(request.Hospital)
            ? await PacienteRules.ResolveHospitalAsync(_context, clinicaId, request.HospitalId, request.Hospital, cancellationToken)
            : null;
        var convenio = await PacienteRules.ResolveConvenioAsync(_context, clinicaId, request.ConvenioId, request.Convenio, cancellationToken);
        var opmeFornecedor = await PacienteRules.ResolveOpmeFornecedorAsync(_context, clinicaId, request.OpmeFornecedorId, request.OpmeFornecedor, cancellationToken);
        var procedimentos = await PacienteRules.ResolveProcedimentosAsync(_cbhpmCache, request.Procedimentos,
            request.CbhpmCodigo, request.Procedimento, request.CbhpmPorte, cancellationToken);
        var procedimentoPrincipal = procedimentos.FirstOrDefault();
        var temporaryPassword = TemporaryPasswordGenerator.Generate();
        passwordPolicy.Validate(temporaryPassword);
        var user = new User
        {
            ClinicaId = clinicaId,
            Nome = request.NomePaciente.Trim(),
            Email = email,
            Telefone = telefone,
            Cpf = cpf,
            FotoPerfil = fotoPerfil,
            Senha = _passwordHasher.HashPassword(temporaryPassword),
            DataCadastro = DateTime.UtcNow,
            DataNascimento = request.DataNascimento,
            Ativo = request.Ativo,
            PrecisaTrocarSenha = true,
            PerfilId = Perfil.PacientesId
        };

        _context.Users.Add(user);
        await _context.SaveChangesAsync(cancellationToken);
        await GlobalIdentityService.EnsureForUserAsync(_context, user, cancellationToken);

        var paciente = new Paciente
        {
            ClinicaId = clinicaId,
            UserId = user.Id,
            User = user,
            Data = request.Data,
            DataAtendimento = request.DataAtendimento,
            TipoCirurgia = request.TipoCirurgia,
            NomePaciente = user.Nome,
            EmailContato = PacienteRules.TrimOptional(request.EmailContato),
            Diagnostico = diagnostico,
            TratamentoMedico = tratamentoMedico,
            HospitalId = hospital?.Id,
            HospitalReferencia = hospital?.Referencia,
            Hospital = hospital?.Nome,
            MedicoUserId = medico.UserId,
            Medico = medico.Nome,
            MedicoAuxiliar1UserId = medicoAuxiliar1.UserId,
            MedicoAuxiliar1 = medicoAuxiliar1.Nome,
            MedicoAuxiliar2UserId = medicoAuxiliar2.UserId,
            MedicoAuxiliar2 = medicoAuxiliar2.Nome,
            ConvenioId = convenio?.Id,
            ConvenioReferencia = convenio?.Referencia,
            Convenio = convenio?.Descricao,
            OpmeFornecedorId = opmeFornecedor?.Id > 0 ? opmeFornecedor.Id : null,
            OpmeFornecedorReferencia = opmeFornecedor?.FornecedorReferencia,
            OpmeFornecedor = opmeFornecedor?.Fornecedor,
            CbhpmCodigo = procedimentoPrincipal?.Codigo,
            CbhpmPorte = procedimentoPrincipal?.Porte,
            Procedimento = procedimentoPrincipal?.Nome,
            Autorizacao = PacienteRules.TrimOptional(request.Autorizacao),
            Pagamento = PacienteRules.TrimOptional(request.Pagamento),
            RepasseGlosa = PacienteRules.TrimOptional(request.RepasseGlosa),
            StatusPago = request.StatusPago,
            Procedimentos = PacienteRules.ToPacienteProcedimentos(procedimentos, clinicaId)
        };

        _context.Pacientes.Add(paciente);
        var faturamento = FaturamentoMedicoSync.EnsureSynced(paciente, DateTime.UtcNow);
        faturamento.DataPagamento = request.StatusPago ? request.DataPagamento : null;
        PrazoRecursoGlosaRules.Apply(faturamento, request.DataGlosa, request.PrazoRecursoGlosa,
            request.DataEnvioRecursoGlosa, convenio?.Referencia.PrazoRecursoGlosaDias);
        await PacienteRules.ApplyMotivoGlosaAsync(_context, faturamento, clinicaId, request.MotivoGlosaId, request.MotivoGlosa,
            cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);

        var invitationSent = await FirstAccessInvitation.TrySendAsync(
            _context,
            _passwordResetNotificationSender,
            user,
            _logger,
            cancellationToken,
            _registrosEnvio,
            request.CurrentUserId);
        var response = PacienteMapper.ToDto(paciente);
        response.ConvitePrimeiroAcessoEnviado = invitationSent;
        return response;
    }
}
