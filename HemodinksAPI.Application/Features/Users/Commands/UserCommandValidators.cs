using HemodinksAPI.Application.Security;
using HemodinksAPI.Application.Validation;
using HemodinksAPI.Domain.Exceptions;

namespace HemodinksAPI.Application.Features.Users.Commands;

public sealed class CreateUserCommandValidator : IRequestValidator<CreateUserCommand>
{
    public void Validate(CreateUserCommand request)
    {
        UserCommandValidator.ValidateProfile(request);
    }
}

public sealed class UpdateUserCommandValidator : IRequestValidator<UpdateUserCommand>
{
    public void Validate(UpdateUserCommand request)
    {
        if (request.Id <= 0)
        {
            throw new BusinessRuleException("Usuario invalido.");
        }

        UserCommandValidator.ValidateProfile(request);
    }
}

public sealed class ChangePasswordCommandValidator : IRequestValidator<ChangePasswordCommand>
{
    public void Validate(ChangePasswordCommand request)
    {
        if (request.UserId <= 0)
        {
            throw new BusinessRuleException("Usuario invalido.");
        }

        if (string.IsNullOrWhiteSpace(request.SenhaAtual))
        {
            throw new BusinessRuleException("Informe a senha atual.");
        }

        HemodinksAPI.Application.Security.NewPasswordPolicy.ValidateLength(request.NovaSenha);
    }
}

internal static class UserCommandValidator
{
    public static void ValidateProfile(CreateUserCommand request)
    {
        ValidateNome(request.Nome);
        // O e-mail é opcional no cadastro, mas o domínio interno é reservado ao servidor.
        if (!string.IsNullOrWhiteSpace(request.Email) && TechnicalEmail.IsForbiddenFromClient(request.Email))
        {
            throw new BusinessRuleException("Informe um email valido ou deixe o campo vazio.");
        }

        // Tamanhos das colunas de Users.
        FieldLength.Ensure(request.Nome, 255, "O nome");
        FieldLength.Ensure(request.Email, 255, "O e-mail");
        FieldLength.Ensure(request.Telefone, 20, "O telefone");
    }

    public static void ValidateProfile(UpdateUserCommand request)
    {
        ValidateNome(request.Nome);
        if (string.IsNullOrWhiteSpace(request.Email))
        {
            throw new BusinessRuleException("Email obrigatorio");
        }

        // Tamanhos das colunas de Users.
        FieldLength.Ensure(request.Nome, 255, "O nome");
        FieldLength.Ensure(request.Email, 255, "O e-mail");
        FieldLength.Ensure(request.Telefone, 20, "O telefone");
    }

    private static void ValidateNome(string? nome)
    {
        if (string.IsNullOrWhiteSpace(nome))
        {
            throw new BusinessRuleException("Nome obrigatorio");
        }
    }
}
