namespace HemodinksAPI.Api;

// Cota de envio do "Deixe sua mensagem", local ao processo como os demais limites HTTP. O limitador do ASP.NET não
// devolve permissões; aqui a vaga é reservada antes do envio e devolvida só quando o provedor de email falha.
public sealed class SupportMessageQuota(TimeProvider timeProvider)
{
    public const int PermitLimit = 5;
    public static readonly TimeSpan Window = TimeSpan.FromHours(1);

    private readonly Lock gate = new();
    private readonly Dictionary<string, Usage> usages = new(StringComparer.Ordinal);
    private DateTimeOffset nextCleanup = DateTimeOffset.MinValue;

    // Nulo quando a cota acabou; retryAfter informa quanto falta para a janela reabrir.
    public Reservation? TryReserve(string key, out TimeSpan retryAfter)
    {
        var now = timeProvider.GetUtcNow();
        retryAfter = TimeSpan.Zero;
        lock (gate)
        {
            RemoveExpired(now);
            if (!usages.TryGetValue(key, out var usage) || usage.ExpiresAt <= now)
                usages[key] = usage = new Usage(now + Window);
            if (usage.Count >= PermitLimit)
            {
                retryAfter = usage.ExpiresAt - now;
                return null;
            }
            usage.Count++;
            return new Reservation(this, usage);
        }
    }

    private void RemoveExpired(DateTimeOffset now)
    {
        if (now < nextCleanup) return;
        nextCleanup = now + TimeSpan.FromMinutes(1);
        foreach (var key in usages.Where(item => item.Value.ExpiresAt <= now).Select(item => item.Key).ToList())
            usages.Remove(key);
    }

    internal sealed class Usage(DateTimeOffset expiresAt)
    {
        public DateTimeOffset ExpiresAt { get; } = expiresAt;
        public int Count { get; set; }
    }

    // Presa à janela em que foi feita: devolver depois da virada não libera vaga na janela nova.
    public sealed class Reservation
    {
        private readonly SupportMessageQuota quota;
        private readonly Usage usage;
        private bool released;

        internal Reservation(SupportMessageQuota quota, Usage usage)
        {
            this.quota = quota;
            this.usage = usage;
        }

        public void Release()
        {
            lock (quota.gate)
            {
                if (released) return;
                released = true;
                usage.Count--;
            }
        }
    }
}
