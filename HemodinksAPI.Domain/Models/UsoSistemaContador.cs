namespace HemodinksAPI.Domain.Models;

// Uso do sistema: quantas vezes uma tela foi aberta ou uma ação foi usada, por clínica e dia (data de Brasília).
// Só o agregado: não guarda usuário, IP nem o registro aberto.
public class UsoSistemaContador : IClinicaOwnedEntity
{
    public long Id { get; set; }

    public int ClinicaId { get; set; }

    public Clinica Clinica { get; set; } = null!;

    public DateOnly Dia { get; set; }

    // Chave do catálogo fixo (UsoSistemaCatalogo), por exemplo "tela:pacientes" ou "acao:calculadora".
    public string Chave { get; set; } = null!;

    public int Total { get; set; }
}
