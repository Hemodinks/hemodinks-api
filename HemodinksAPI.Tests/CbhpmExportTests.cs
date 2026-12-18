extern alias workers;

using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using HemodinksAPI.Application.Async;
using HemodinksAPI.Domain.Models;
using HemodinksAPI.Infrastructure.Data;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using FileExportFunction = workers::HemodinksAPI.Workers.Functions.FileExportFunction;

namespace HemodinksAPI.Tests;

// #567: the queued CBHPM export carries the table rows instead of request metadata only.
public sealed class CbhpmExportTests : ApiEndpointTestBase
{
    [Theory]
    [InlineData("xlsx")]
    [InlineData("pdf")]
    public async Task CbhpmExport_CarriesFilteredRowsInCodeOrderAndRendersThem(string format)
    {
        var queue = new CapturingFileExportQueue();
        using var factory = CbhpmExportFactory(queue);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);
        await SeedCodesAsync(factory);

        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync("/api/exports/", new
        {
            resource = "cbhpm", format, filters = new Dictionary<string, string?> { ["codigo"] = "9.98.77" }
        })).StatusCode);

        var message = Assert.Single(queue.Messages);
        var snapshot = Assert.IsType<FileExportSnapshot>(message.Snapshot);
        Assert.Equal(["Codigo", "Procedimento", "Porte", "Custo operacional", "Valor referencia"], snapshot.Columns);
        Assert.Equal(["99877011", "99877022", "99877033"], snapshot.Rows.Select(row => row[0]));
        Assert.Equal(3, snapshot.TotalRows);
        Assert.Empty(snapshot.Totals);
        Assert.Equal(["99877011", "Procedimento exportado 567", "2B", "12.50", "67.82"], snapshot.Rows[0]);

        var output = await RenderAsync(message);
        Assert.Contains("99877011", output);
        Assert.Contains("Valor referencia", output);
        Assert.DoesNotContain("Solicitacao legada", output);
        Assert.DoesNotContain("Totais por tipo de cirurgia", output);
    }

    [Fact]
    public async Task CbhpmExport_RespectsRequestedDescendingOrder()
    {
        var queue = new CapturingFileExportQueue();
        using var factory = CbhpmExportFactory(queue);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);
        await SeedCodesAsync(factory);

        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync("/api/exports/", new
        {
            resource = "cbhpm", format = "xlsx",
            filters = new Dictionary<string, string?> { ["codigo"] = "9.98.77", ["sortBy"] = "codigo", ["sortDirection"] = "desc" }
        })).StatusCode);

        Assert.Equal(["99877033", "99877022", "99877011"],
            Assert.Single(queue.Messages).Snapshot!.Rows.Select(row => row[0]));
    }

    [Fact]
    public async Task CbhpmExport_RejectsFullTableWithoutTruncationOrQueueing()
    {
        var queue = new CapturingFileExportQueue();
        using var factory = CbhpmExportFactory(queue);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);

        var response = await client.PostAsJsonAsync("/api/exports/", new { resource = "cbhpm", format = "pdf" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("filtros", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(queue.Messages);
    }

    [Theory]
    [InlineData("medico", "x")]
    [InlineData("page", "2")]
    [InlineData("clinicaId", "2")]
    [InlineData("sortBy", "capitulo")]
    [InlineData("sortDirection", "sideways")]
    [InlineData("tipoCirurgia", "Eletiva")]
    public async Task CbhpmExport_RejectsUnsupportedOrInvalidFiltersWithoutQueueing(string key, string value)
    {
        var queue = new CapturingFileExportQueue();
        using var factory = CbhpmExportFactory(queue);
        using var client = factory.CreateClient();
        await AuthenticateAsync(client);

        var response = await client.PostAsJsonAsync("/api/exports/", new
        {
            resource = "cbhpm", format = "xlsx",
            filters = new Dictionary<string, string?> { ["codigo"] = "9.98.77", [key] = value }
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(queue.Messages);
    }

    private static async Task SeedCodesAsync(HemodinksApiFactory factory)
    {
        // CBHPM is a public reference table (no ClinicaId); codes unique to this test keep the filter exact.
        // The query returns codes digits-only (CbhpmCodigoUtils.Normalize), the same as the listing.
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.CbhpmGeral.AddRange(
            new CbhpmGeral { Codigo = "9.98.77.03-3", Procedimento = "Procedimento exportado 567 C", Porte = "4A", ValorReferencia = 90m },
            new CbhpmGeral { Codigo = "9.98.77.01-1", Procedimento = "Procedimento exportado 567", Porte = "2B", CustoOperacional = 12.5m, ValorReferencia = 67.82m },
            new CbhpmGeral { Codigo = "9.98.77.02-2", Procedimento = "Procedimento exportado 567 B", Porte = "3A" });
        await db.SaveChangesAsync();
    }

    private static HemodinksApiFactory CbhpmExportFactory(CapturingFileExportQueue queue) => new(services =>
    {
        services.Remove(services.First(item => item.ServiceType == typeof(IFileExportQueue)));
        services.AddSingleton<IFileExportQueue>(queue);
    });

    private static async Task<string> RenderAsync(FileExportQueueMessage message)
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AzureWebJobsStorage"] = $"DefaultEndpointsProtocol=http;AccountName=cbhpmtest;AccountKey={Convert.ToBase64String(new byte[32])};BlobEndpoint=http://127.0.0.1:{port}/cbhpmtest;"
        }).Build();
        var server = Task.Run(async () =>
        {
            byte[] result = [];
            for (var index = 0; index < 2; index++)
            {
                var context = await listener.GetContextAsync().WaitAsync(timeout.Token);
                using var body = new MemoryStream();
                await context.Request.InputStream.CopyToAsync(body, timeout.Token);
                if (index == 1) result = body.ToArray();
                context.Response.StatusCode = 201;
                context.Response.Headers["ETag"] = "\"cbhpm-etag\"";
                context.Response.Headers["Last-Modified"] = DateTime.UtcNow.ToString("R");
                context.Response.Close();
            }
            return result;
        }, timeout.Token);
        await new FileExportFunction(configuration, NullLogger<FileExportFunction>.Instance).GenerateFileExport(
            JsonSerializer.Serialize(message, new JsonSerializerOptions(JsonSerializerDefaults.Web)), timeout.Token);
        var bytes = await server;
        if (message.Format != "xlsx") return Encoding.Latin1.GetString(bytes);
        using var archive = new ZipArchive(new MemoryStream(bytes));
        using var reader = new StreamReader(archive.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        return await reader.ReadToEndAsync();
    }
}
