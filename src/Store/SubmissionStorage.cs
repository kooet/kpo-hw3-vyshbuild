using System.Text.Json;
using VyshBuild.Contracts;

namespace VyshBuild.Store;

public sealed class SubmissionStorage
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _root;

    public SubmissionStorage(string root)
    {
        _root = Path.GetFullPath(root);
        Directory.CreateDirectory(_root);
    }

    public async Task<Submission> SaveAsync(string student, string assignmentId, IFormFile file,
        CancellationToken ct)
    {
        var name = Limits.NormalizeFileName(file.FileName);
        if (name is null)
            throw new ArgumentException("Некорректное имя файла.");

        var submission = new Submission(Guid.NewGuid(), student, assignmentId,
            name, file.Length, DateTimeOffset.UtcNow);
        string temporary = Path.Combine(_root, "." + submission.Id.ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            await using (var stream = File.Create(Path.Combine(temporary, "artifact")))
                await file.CopyToAsync(stream, ct);
            await File.WriteAllTextAsync(Path.Combine(temporary, "submission.json"),
                JsonSerializer.Serialize(submission, Json), ct);
            Directory.Move(temporary, DirectoryPath(submission.Id));
            return submission;
        }
        finally
        {
            if (Directory.Exists(temporary))
                Directory.Delete(temporary, true);
        }
    }

    public async Task<Submission?> FindAsync(Guid id, CancellationToken ct)
    {
        string path = Path.Combine(DirectoryPath(id), "submission.json");
        if (!File.Exists(path))
            return null;
        return JsonSerializer.Deserialize<Submission>(await File.ReadAllTextAsync(path, ct), Json);
    }

    public async Task<Submission[]> ListAsync(string assignmentId, CancellationToken ct)
    {
        var submissions = new List<Submission>();
        foreach (string directory in Directory.EnumerateDirectories(_root))
        {
            if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out var id))
                continue;
            var submission = await FindAsync(id, ct);
            if (submission?.AssignmentId == assignmentId)
                submissions.Add(submission);
        }
        return submissions.OrderByDescending(s => s.SubmittedAt).ThenBy(s => s.Id).ToArray();
    }

    public string ArtifactPath(Guid id) => Path.Combine(DirectoryPath(id), "artifact");

    private string DirectoryPath(Guid id) => Path.Combine(_root, id.ToString("N"));
}
