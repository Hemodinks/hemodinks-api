using System.Net;
using System.Text.Json;

namespace HemodinksAPI.Tests;

// #486 (achado do ZAP, #474): o OpenAPI repetia o operationId entre GET e HEAD das rotas de saúde, o que invalida o
// documento para importadores (ZAP, geradores de cliente).
public sealed class OpenApiDocumentTests
{
    [Fact]
    public async Task OperationIds_AreUnique()
    {
        using var document = await GetDocumentAsync();

        var operationIds = document.RootElement.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject())
            .Where(operation => operation.Value.ValueKind == JsonValueKind.Object
                && operation.Value.TryGetProperty("operationId", out _))
            .Select(operation => operation.Value.GetProperty("operationId").GetString())
            .ToList();

        Assert.NotEmpty(operationIds);
        Assert.Empty(operationIds.GroupBy(id => id).Where(group => group.Count() > 1).Select(group => group.Key));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/healthz")]
    [InlineData("/readyz")]
    [InlineData("/livez")]
    public async Task HealthRoute_DocumentsGetOnly_AndStillAnswersHead(string route)
    {
        using var document = await GetDocumentAsync();
        var operations = document.RootElement.GetProperty("paths").GetProperty(route);
        Assert.True(operations.TryGetProperty("get", out _));
        Assert.False(operations.TryGetProperty("head", out _));

        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient();
        var head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, route));
        Assert.NotEqual(HttpStatusCode.MethodNotAllowed, head.StatusCode);
        Assert.NotEqual(HttpStatusCode.NotFound, head.StatusCode);
    }

    private static async Task<JsonDocument> GetDocumentAsync()
    {
        using var factory = new HemodinksApiFactory();
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var response = await client.GetAsync("/swagger/v1/swagger.json");
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }
}
