using VyshBuild.Analysis;
using VyshBuild.Contracts;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton(new ReportStorage(builder.Configuration["StoragePath"] ?? "data/analysis"));
builder.Services.AddSingleton<BuildAnalyzer>();
builder.Services.AddHttpClient("store", client =>
{
    client.BaseAddress = new Uri(builder.Configuration["Services:Store"] ?? "http://localhost:8081/");
    client.Timeout = TimeSpan.FromSeconds(10);
});
var app = builder.Build();

app.Use(async (context, next) =>
{
    try { await next(context); }
    catch (RemoteFailure ex) when (!context.Response.HasStarted)
    {
        context.Response.StatusCode = ex.Status;
        await context.Response.WriteAsJsonAsync(new ApiError("store_error", ex.Message));
    }
    catch (Exception ex) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
    {
        app.Logger.LogError(ex, "Analysis request failed");
        context.Response.StatusCode = 500;
        await context.Response.WriteAsJsonAsync(new ApiError("analysis_error", "Не удалось сформировать отчёт."));
    }
});

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapPost("/reports/{id:guid}", async (Guid id, ReportStorage storage,
    BuildAnalyzer analyzer, IHttpClientFactory factory, CancellationToken ct) =>
{
    var existing = await storage.FindAsync(id, ct);
    if (existing is not null)
        return Results.Ok(existing);
    var store = new RemoteService(factory.CreateClient("store"), "Store");
    var submission = await store.GetAsync<Submission>($"submissions/{id}", ct);
    byte[] bytes = await store.GetBytesAsync($"submissions/{id}/artifact", ct);
    var report = analyzer.Analyze(submission, bytes);
    return Results.Ok(await storage.SaveAsync(report, ct));
});

app.MapGet("/reports/{id:guid}", async (Guid id, ReportStorage storage, CancellationToken ct) =>
{
    var report = await storage.FindAsync(id, ct);
    return report is null
        ? Results.NotFound(new ApiError("report_not_found", "Отчёт ещё не сформирован или сдача не найдена."))
        : Results.Ok(report);
});

app.MapGet("/reports", async (string? assignmentId, ReportStorage storage, CancellationToken ct) =>
{
    if (!Limits.ValidAssignment(assignmentId))
        return Results.BadRequest(new ApiError("invalid_assignment", "Некорректный идентификатор задания."));
    return Results.Ok(await storage.ListAsync(assignmentId!, ct));
});

app.Run();
