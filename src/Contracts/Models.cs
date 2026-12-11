namespace VyshBuild.Contracts;

public static class Limits
{
    public const long MaxFileBytes = 10 * 1024 * 1024;
    public const long MaxRequestBytes = MaxFileBytes + 1024 * 1024;

    public static bool ValidAssignment(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 100 &&
        value.All(c => char.IsLetterOrDigit(c) || c is '-' or '_');

    public static string? NormalizeFileName(string value)
    {
        string name = Path.GetFileName(value.Replace('\\', '/'));
        return string.IsNullOrWhiteSpace(name) || name is "." or ".." ||
            name.Length > 255 || name.Contains('"') || name.Any(char.IsControl) ? null : name;
    }

    public static bool ValidStudent(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 100 &&
        !value.Any(char.IsControl);
}

public sealed record Submission(Guid Id, string Student, string AssignmentId,
    string FileName, long Size, DateTimeOffset SubmittedAt);

public sealed record BuildReport(Guid SubmissionId, string AssignmentId,
    string Status, bool Success, DateTimeOffset CheckedAt, string[] Details);

public sealed record SubmissionResult(Submission Submission, BuildReport Report);

public sealed record SummaryItem(Submission Submission, string Status, bool? Success,
    BuildReport? Report);

public sealed record AssignmentSummary(string AssignmentId, int Total, int Succeeded,
    int Failed, int NotAnalyzed, SummaryItem[] Submissions);

public sealed record ApiError(string Error, string Message, Guid? SubmissionId = null);
