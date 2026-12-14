namespace HemodinksAPI.Application.Tenancy;

public sealed class ClinicaContext : IClinicaContext
{
    public int? ClinicaId { get; private set; }

    public string? ClinicaSlug { get; private set; }

    public bool IsResolved => ClinicaId.HasValue;

    public bool IsPlatformScope { get; private set; }

    public void SetCurrent(int clinicaId, string clinicaSlug)
    {
        if (clinicaId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(clinicaId));
        }

        ClinicaId = clinicaId;
        ClinicaSlug = clinicaSlug;
        IsPlatformScope = false;
    }

    internal void SetPlatformScope()
    {
        ClinicaId = null;
        ClinicaSlug = null;
        IsPlatformScope = true;
    }

    public int GetRequiredClinicaId()
    {
        return ClinicaId
            ?? throw new InvalidOperationException("Clinica atual nao resolvida para a requisicao.");
    }
}
