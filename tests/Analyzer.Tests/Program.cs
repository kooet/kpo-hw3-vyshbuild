using System.IO.Compression;
using System.Text;
using VyshBuild.Analysis;
using VyshBuild.Contracts;

var analyzer = new BuildAnalyzer();
const string project = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>";
const string source = "System.Console.WriteLine(\"Hello\");";

var cases = new (string Name, string File, byte[] Bytes, bool Expected)[]
{
    ("valid C#", "Program.cs", Text(source), true),
    ("empty", "Empty.cs", [], false),
    ("whitespace", "Empty.cs", Text(" \n\t"), false),
    ("invalid UTF-8", "Binary.cs", [0xff, 0x00], false),
    ("Python", "main.py", Text("print('hello')"), true),
    ("JavaScript", "main.js", Text("console.log('hello')"), true),
    ("unsupported", "README.md", Text("Hello"), false),
    ("valid project", "project.zip", Archive(("app/app.csproj", project), ("app/Program.cs", source)), true),
    ("README only", "readme.zip", Archive(("README.md", "Hello")), false),
    ("invalid XML", "bad.zip", Archive(("app.csproj", "<Project>"), ("Program.cs", source)), false),
    ("wrong XML root", "bad.zip", Archive(("app.csproj", "<Other/>"), ("Program.cs", source)), false),
    ("no source", "bad.zip", Archive(("app.csproj", project)), false),
    ("generated source only", "bad.zip", Archive(("app.csproj", project), ("obj/Generated.cs", source)), false),
    ("source outside project", "bad.zip", Archive(("app/app.csproj", project), ("other/Program.cs", source)), false),
    ("traversal path", "bad.zip", Archive(("../Program.cs", source), ("app.csproj", project)), false),
    ("duplicate path", "bad.zip", Archive(("app.csproj", project), ("Program.cs", source), ("program.cs", source)), false),
    ("DTD forbidden", "bad.zip", Archive(("app.csproj", "<!DOCTYPE Project [<!ENTITY x 'test'>]><Project>&x;</Project>"), ("Program.cs", source)), false),
    ("corrupt ZIP", "bad.zip", Text("not a zip"), false),
    ("empty ZIP", "empty.zip", Archive(), false),
    ("too many entries", "many.zip", Archive(Enumerable.Range(0, 501).Select(i => ($"{i}.txt", "x")).ToArray()), false),
    ("exact upload limit", "large.cs", Text(new string('x', (int)Limits.MaxFileBytes)), true),
    ("upload over limit", "large.cs", Text(new string('x', (int)Limits.MaxFileBytes + 1)), false),
    ("UTF-8 BOM only", "empty.cs", [0xef, 0xbb, 0xbf], false),
    ("NUL in source", "bad.cs", Text("hello\0world"), false),
    ("uppercase extension", "PROGRAM.CS", Text(source), true),
    ("explicit directory", "ok.zip", Archive(("app/", ""), ("app/app.csproj", project), ("app/Program.cs", source)), true),
    ("directory with payload", "bad.zip", Archive(("app/", "x"), ("app/app.csproj", project), ("app/Program.cs", source)), false),
    ("absolute path", "bad.zip", Archive(("/Program.cs", source), ("app.csproj", project)), false),
    ("Windows traversal", "bad.zip", Archive(("..\\Program.cs", source), ("app.csproj", project)), false),
    ("double separator", "bad.zip", Archive(("app//Program.cs", source), ("app.csproj", project)), false),
    ("file and directory conflict", "bad.zip", Archive(("app", "x"), ("app/app.csproj", project), ("app/Program.cs", source)), false),
    ("reversed path conflict", "bad.zip", Archive(("app/app.csproj", project), ("app/Program.cs", source), ("APP", "x")), false),
    ("duplicate directory", "bad.zip", Archive(("app/", ""), ("APP/", ""), ("app/app.csproj", project), ("app/Program.cs", source)), false),
    ("deep path", "bad.zip", Archive((string.Concat(Enumerable.Repeat("a/", 32)) + "Program.cs", source), ("app.csproj", project)), false),
    ("exact entry count", "ok.zip", Archive(new[] { ("app.csproj", project), ("Program.cs", source) }.Concat(Enumerable.Range(0, 498).Select(i => ($"{i}.txt", "x"))).ToArray()), true),
    ("expanded total too large", "bad.zip", Archive(("1.txt", new string('x', (int)Limits.MaxFileBytes)), ("2.txt", new string('x', (int)Limits.MaxFileBytes)), ("3.txt", new string('x', (int)Limits.MaxFileBytes)), ("app.csproj", project), ("Program.cs", source)), false),
    ("expanded entry too large", "large.zip", Archive(("big.txt", new string('x', (int)Limits.MaxFileBytes + 1))), false)
};

int passed = 0;
foreach (var test in cases)
{
    var submission = new Submission(Guid.NewGuid(), "Test", "HW-3", test.File,
        test.Bytes.Length, DateTimeOffset.UtcNow);
    var report = analyzer.Analyze(submission, test.Bytes);
    if (report.Success != test.Expected || report.Status != (test.Expected ? "Succeeded" : "Failed") ||
        report.SubmissionId != submission.Id || report.AssignmentId != submission.AssignmentId || report.Details.Length == 0)
        throw new Exception($"Failed: {test.Name}: {string.Join("; ", report.Details)}");
    Console.WriteLine($"PASS: {test.Name}");
    passed++;
}

var mismatch = new Submission(Guid.NewGuid(), "Test", "HW-3", "Program.cs", 999, DateTimeOffset.UtcNow);
if (analyzer.Analyze(mismatch, Text(source)).Success)
    throw new Exception("Failed: size mismatch");
Console.WriteLine($"PASS: size mismatch\n{passed + 1} tests passed.");

string storagePath = Path.Combine(Path.GetTempPath(), $"vyshbuild-{Guid.NewGuid():N}");
try
{
    var storage = new ReportStorage(storagePath);
    for (int attempt = 0; attempt < 20; attempt++)
    {
        Guid id = Guid.NewGuid();
        var candidates = Enumerable.Range(0, 16).Select(i => new BuildReport(id, "HW-3",
            "Succeeded", true, DateTimeOffset.UtcNow.AddTicks(i), [$"Candidate {i}"])).ToArray();
        var saved = await Task.WhenAll(candidates.Select(candidate => Task.Run(() =>
            storage.SaveAsync(candidate, CancellationToken.None))));
        var persisted = await storage.FindAsync(id, CancellationToken.None);
        if (persisted is null || saved.Any(r => r.CheckedAt != persisted.CheckedAt ||
            !r.Details.SequenceEqual(persisted.Details)))
            throw new Exception("Failed: concurrent report storage");
        var restarted = new ReportStorage(storagePath);
        var retried = await restarted.SaveAsync(candidates[0] with { Details = ["Replacement"] }, CancellationToken.None);
        if (retried.CheckedAt != persisted.CheckedAt || !retried.Details.SequenceEqual(persisted.Details))
            throw new Exception("Failed: immutable report after restart");
    }
    if (Directory.GetFiles(storagePath, "*.json").Length != 20 ||
        Directory.GetFiles(storagePath, "*.tmp").Length != 0)
        throw new Exception("Failed: report file count");
    Console.WriteLine("PASS: concurrent report storage and immutability after restart (20 rounds)");
}
finally
{
    Directory.Delete(storagePath, recursive: true);
}

static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

static byte[] Archive(params (string Name, string Content)[] files)
{
    using var memory = new MemoryStream();
    using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
    {
        foreach (var (name, content) in files)
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(Text(content));
        }
    }
    return memory.ToArray();
}
