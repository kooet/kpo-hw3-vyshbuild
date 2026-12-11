using System.Text.Json;
using VyshBuild.Contracts;

namespace VyshBuild.Analysis;

public sealed class ReportStorage
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _root;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public ReportStorage(string root)
    {
        _root = Path.GetFullPath(root);
        Directory.CreateDirectory(_root);
    }

    public async Task<BuildReport?> FindAsync(Guid id, CancellationToken ct)
    {
        string path = ReportPath(id);
        if (!File.Exists(path))
            return null;
        return JsonSerializer.Deserialize<BuildReport>(await File.ReadAllTextAsync(path, ct), Json);
    }

    public async Task<BuildReport> SaveAsync(BuildReport report, CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            var existing = await FindAsync(report.SubmissionId, ct);
            if (existing is not null)
                return existing;

            string path = ReportPath(report.SubmissionId);
            string temporary = Path.Combine(_root, $".{Guid.NewGuid():N}.tmp");
            try
            {
                await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(report, Json), ct);
                File.Move(temporary, path);
                return report;
            }
            finally
            {
                File.Delete(temporary);
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<BuildReport[]> ListAsync(string assignmentId, CancellationToken ct)
    {
        var reports = new List<BuildReport>();
        foreach (string path in Directory.EnumerateFiles(_root, "*.json"))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id))
                continue;
            var report = await FindAsync(id, ct);
            if (report?.AssignmentId == assignmentId)
                reports.Add(report);
        }
        return reports.OrderByDescending(r => r.CheckedAt).ThenBy(r => r.SubmissionId).ToArray();
    }

    private string ReportPath(Guid id) => Path.Combine(_root, $"{id:N}.json");
}
