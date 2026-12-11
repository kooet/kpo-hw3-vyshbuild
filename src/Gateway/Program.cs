using Microsoft.AspNetCore.Http.Features;
using VyshBuild.Contracts;
using VyshBuild.Gateway;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = Limits.MaxRequestBytes);
builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = Limits.MaxRequestBytes);
builder.Services.AddHttpClient("store", client =>
{
    client.BaseAddress = new Uri(builder.Configuration["Services:Store"] ?? "http://localhost:8081/");
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddHttpClient("analysis", client =>
{
    client.BaseAddress = new Uri(builder.Configuration["Services:Analysis"] ?? "http://localhost:8082/");
    client.Timeout = TimeSpan.FromSeconds(35);
});
builder.Services.AddScoped<SubmissionWorkflow>();
var app = builder.Build();

app.Use(async (context, next) =>
{
    try { await next(context); }
    catch (RemoteFailure ex) when (!context.Response.HasStarted)
    {
        context.Response.StatusCode = ex.Status;
        await context.Response.WriteAsJsonAsync(new ApiError("service_error", ex.Message));
    }
    catch (BadHttpRequestException ex) when (!context.Response.HasStarted)
    {
        context.Response.StatusCode = ex.StatusCode;
        await context.Response.WriteAsJsonAsync(new ApiError("invalid_request", "Некорректный запрос или превышен лимит размера."));
    }
    catch (Exception ex) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
    {
        app.Logger.LogError(ex, "Unexpected gateway error");
        context.Response.StatusCode = 500;
        await context.Response.WriteAsJsonAsync(new ApiError("internal_error", "Не удалось обработать запрос."));
    }
});
app.UseStatusCodePages(async context =>
{
    var response = context.HttpContext.Response;
    await response.WriteAsJsonAsync(new ApiError("http_error",
        response.StatusCode == 404 ? "Ресурс не найден." : $"Ошибка HTTP {response.StatusCode}."));
});
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapPost("/submissions", async (HttpRequest request, SubmissionWorkflow workflow, CancellationToken ct) =>
{
    if (!request.HasFormContentType ||
        request.ContentType?.Split(';', 2)[0].Trim().Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase) != true)
        return Results.BadRequest(new ApiError("invalid_form", "Ожидается multipart/form-data."));
    IFormCollection form;
    try { form = await request.ReadFormAsync(ct); }
    catch (InvalidDataException)
    {
        return Results.BadRequest(new ApiError("invalid_form", "Некорректная форма или превышен лимит запроса."));
    }
    string student = form["student"].ToString().Trim();
    string assignment = form["assignmentId"].ToString().Trim();
    var file = form.Files.GetFile("file");
    if (form["student"].Count != 1 || form["assignmentId"].Count != 1 ||
        !Limits.ValidStudent(student) || !Limits.ValidAssignment(assignment) || file is null || form.Files.Count != 1)
        return Results.BadRequest(new ApiError("invalid_submission", "Укажите студента, идентификатор задания и один файл."));
    if (file.Length > Limits.MaxFileBytes)
        return Results.Json(new ApiError("file_too_large", "Максимальный размер файла — 10 МиБ."), statusCode: 413);
    string? fileName = Limits.NormalizeFileName(file.FileName);
    if (fileName is null)
        return Results.BadRequest(new ApiError("invalid_file", "Некорректное имя файла."));

    var submission = await workflow.StoreAsync(student, assignment, file, fileName, ct);
    try
    {
        var report = await workflow.AnalyzeAsync(submission.Id, ct);
        return Results.Created($"/submissions/{submission.Id}/report", new SubmissionResult(submission, report));
    }
    catch (RemoteFailure ex)
    {
        return Results.Json(new ApiError("analysis_error", $"Сдача сохранена. {ex.Message} Можно повторить анализ по ID.",
            submission.Id), statusCode: ex.Status);
    }
});

app.MapGet("/submissions/{id:guid}", async (Guid id, SubmissionWorkflow workflow, CancellationToken ct) =>
    Results.Ok(await workflow.FindSubmissionAsync(id, ct)));

app.MapGet("/submissions/{id:guid}/artifact", async (Guid id, SubmissionWorkflow workflow, CancellationToken ct) =>
{
    var submission = await workflow.FindSubmissionAsync(id, ct);
    var bytes = await workflow.GetArtifactAsync(id, ct);
    return Results.File(bytes, "application/octet-stream", submission.FileName);
});

app.MapGet("/submissions/{id:guid}/report", async (Guid id, SubmissionWorkflow workflow, CancellationToken ct) =>
    Results.Ok(await workflow.GetReportAsync(id, ct)));

app.MapPost("/submissions/{id:guid}/analyze", async (Guid id, SubmissionWorkflow workflow, CancellationToken ct) =>
    Results.Ok(await workflow.AnalyzeAsync(id, ct)));

app.MapGet("/assignments/{assignmentId}/reports", async (string assignmentId, SubmissionWorkflow workflow, CancellationToken ct) =>
{
    if (!Limits.ValidAssignment(assignmentId))
        return Results.BadRequest(new ApiError("invalid_assignment", "Некорректный идентификатор задания."));
    return Results.Ok(await workflow.GetSummaryAsync(assignmentId, ct));
});

app.Run();
