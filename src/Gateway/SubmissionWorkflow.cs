using VyshBuild.Contracts;

namespace VyshBuild.Gateway;

public sealed class SubmissionWorkflow(IHttpClientFactory factory)
{
    private readonly RemoteService _store = new(factory.CreateClient("store"), "Store");
    private readonly RemoteService _analysis = new(factory.CreateClient("analysis"), "Analysis");

    public async Task<Submission> StoreAsync(string student, string assignmentId, IFormFile file,
        string fileName, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(student), "student");
        form.Add(new StringContent(assignmentId), "assignmentId");
        var stream = new StreamContent(file.OpenReadStream());
        form.Add(stream, "file", fileName);
        return await _store.PostAsync<Submission>("submissions", form, ct);
    }

    public Task<Submission> FindSubmissionAsync(Guid id, CancellationToken ct) =>
        _store.GetAsync<Submission>($"submissions/{id}", ct);

    public Task<byte[]> GetArtifactAsync(Guid id, CancellationToken ct) =>
        _store.GetBytesAsync($"submissions/{id}/artifact", ct);

    public Task<BuildReport> AnalyzeAsync(Guid id, CancellationToken ct) =>
        _analysis.PostAsync<BuildReport>($"reports/{id}", null, ct);

    public Task<BuildReport> GetReportAsync(Guid id, CancellationToken ct) =>
        _analysis.GetAsync<BuildReport>($"reports/{id}", ct);

    public async Task<AssignmentSummary> GetSummaryAsync(string assignmentId, CancellationToken ct)
    {
        string query = $"?assignmentId={Uri.EscapeDataString(assignmentId)}";
        var submissions = await _store.GetAsync<Submission[]>("submissions" + query, ct);
        var reports = await _analysis.GetAsync<BuildReport[]>("reports" + query, ct);
        var byId = reports.ToDictionary(r => r.SubmissionId);
        var items = submissions.Select(submission =>
        {
            byId.TryGetValue(submission.Id, out var report);
            return new SummaryItem(submission, report?.Status ?? "NotAnalyzed", report?.Success, report);
        }).ToArray();
        return new AssignmentSummary(assignmentId, items.Length,
            items.Count(i => i.Success == true), items.Count(i => i.Success == false),
            items.Count(i => i.Success is null), items);
    }
}
