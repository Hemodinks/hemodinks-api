namespace HemodinksAPI.Tests;

// #475: as classes que criam e migram um banco no SQL Server de teste rodam em série entre si (e em paralelo com o
// resto da suíte). Com maxParallelThreads 2x, várias migrations simultâneas no mesmo container estouravam o timeout
// de comando (30 s) no CI. Toda classe nova que use SqlServerTestConnection.Create entra nesta coleção.
[CollectionDefinition(Name)]
public sealed class SqlServerTestCollection
{
    public const string Name = "SqlServer";
}
