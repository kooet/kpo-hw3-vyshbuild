using Microsoft.AspNetCore.Http.Features;
using VyshBuild.Contracts;
using VyshBuild.Store;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = Limits.MaxRequestBytes);
builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = Limits.MaxRequestBytes);
builder.Services.AddSingleton(new SubmissionStorage(builder.Configuration["StoragePath"] ?? "data/store"));
var app = builder.Build();

app.Use(async (context, next) =>
{
    try { await next(context); }
    catch (BadHttpRequestException ex) when (!context.Response.HasStarted)
    {
        context.Response.StatusCode = ex.StatusCode;
        await context.Response.WriteAsJsonAsync(new ApiError("invalid_request", "Некорректный запрос или превышен лимит размера."));
    }
    catch (Exception ex) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
    {
        app.Logger.LogError(ex, "Store request failed");
        context.Response.StatusCode = 500;
        await context.Response.WriteAsJsonAsync(new ApiError("store_error", "Не удалось обработать запрос к хранилищу."));
    }
});

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapPost("/submissions", async (HttpRequest request, SubmissionStorage storage, CancellationToken ct) =>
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
    try
    {
        var submission = await storage.SaveAsync(student, assignment, file, ct);
        return Results.Created($"/submissions/{submission.Id}", submission);
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new ApiError("invalid_file", ex.Message));
    }
});

app.MapGet("/submissions/{id:guid}", async (Guid id, SubmissionStorage storage, CancellationToken ct) =>
{
    var submission = await storage.FindAsync(id, ct);
    return submission is null
        ? Results.NotFound(new ApiError("submission_not_found", "Сдача не найдена."))
        : Results.Ok(submission);
});

app.MapGet("/submissions/{id:guid}/artifact", async (Guid id, SubmissionStorage storage, CancellationToken ct) =>
{
    var submission = await storage.FindAsync(id, ct);
    return submission is null || !File.Exists(storage.ArtifactPath(id))
        ? Results.NotFound(new ApiError("artifact_not_found", "Артефакт не найден."))
        : Results.File(storage.ArtifactPath(id), "application/octet-stream", submission.FileName);
});

app.MapGet("/submissions", async (string? assignmentId, SubmissionStorage storage, CancellationToken ct) =>
{
    if (!Limits.ValidAssignment(assignmentId))
        return Results.BadRequest(new ApiError("invalid_assignment", "Некорректный идентификатор задания."));
    return Results.Ok(await storage.ListAsync(assignmentId!, ct));
});

app.Run();
