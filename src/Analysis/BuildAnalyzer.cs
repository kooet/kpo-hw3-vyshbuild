using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using VyshBuild.Contracts;

namespace VyshBuild.Analysis;

public sealed class BuildAnalyzer
{
    private const int MaxEntries = 500;
    private const long MaxExpandedBytes = 30 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public BuildReport Analyze(Submission submission, byte[] bytes)
    {
        var details = new List<string> { $"Файл: {submission.FileName}, {bytes.Length} байт." };
        bool success;
        try
        {
            success = bytes.Length > 0 && bytes.LongLength == submission.Size &&
                bytes.LongLength <= Limits.MaxFileBytes;
            if (!success)
                details.Add("Файл пуст, превышает лимит или размер не совпадает с метаданными.");
            else
                success = Path.GetExtension(submission.FileName).ToLowerInvariant() switch
                {
                    ".zip" => CheckZip(bytes, details),
                    ".cs" or ".py" or ".js" => CheckSource(bytes, details),
                    _ => Reject(details, "Поддерживаются ZIP с C#-проектом и отдельные файлы .cs, .py, .js.")
                };
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or DecoderFallbackException
                                   or XmlException or NotSupportedException)
        {
            success = Reject(details, "Не удалось прочитать содержимое: повреждённый или неподдерживаемый формат.");
        }
        details.Add(success ? "Эвристическая проверка пройдена. Компиляция не выполнялась."
                            : "Эвристическая проверка не пройдена.");
        return new BuildReport(submission.Id, submission.AssignmentId,
            success ? "Succeeded" : "Failed", success, DateTimeOffset.UtcNow, details.ToArray());
    }

    private static bool CheckSource(byte[] bytes, List<string> details)
    {
        if (!IsSource(bytes))
            return Reject(details, "Исходник не содержит непустого текста UTF-8.");
        details.Add("Найден непустой текстовый исходник.");
        return true;
    }

    private static bool CheckZip(byte[] bytes, List<string> details)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        if (zip.Entries.Count == 0 || zip.Entries.Count > MaxEntries)
            return Reject(details, "Архив пуст или содержит больше 500 записей.");

        var files = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var explicitEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long expanded = 0;
        foreach (var entry in zip.Entries)
        {
            string name = entry.FullName.Replace('\\', '/');
            bool isDirectory = name.EndsWith('/');
            string normalized = isDirectory ? name[..^1] : name;
            string[] parts = normalized.Split('/');
            if (normalized.Length > 1024 || parts.Length > 32 || parts.Any(p => p.Length == 0 || p is "." or ".." || p.Contains(':') || p.Any(char.IsControl)))
                return Reject(details, "В архиве обнаружен некорректный путь.");
            if (entry.Length < 0 || entry.Length > Limits.MaxFileBytes ||
                entry.Length > MaxExpandedBytes - expanded)
                return Reject(details, "Превышен допустимый размер распакованного архива.");
            expanded += entry.Length;
            if (!explicitEntries.Add(normalized))
                return Reject(details, "В архиве есть дублирующиеся пути.");
            for (int i = 1; i < parts.Length; i++)
                directories.Add(string.Join("/", parts.Take(i)));
            if (isDirectory)
            {
                if (entry.Length != 0)
                    return Reject(details, "Запись каталога содержит данные.");
                directories.Add(normalized);
            }
            else
                files.Add(normalized, entry);
        }
        if (files.Keys.Any(directories.Contains))
            return Reject(details, "Один путь используется как файл и каталог.");
        details.Add($"Архив прочитан: {files.Count} файлов, заявленный объём {expanded} байт.");

        var contents = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        long actualTotal = 0;
        var buffer = new byte[8192];
        foreach (var (name, entry) in files)
        {
            using var input = entry.Open();
            using var output = new MemoryStream();
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                actualTotal += read;
                if (actualTotal > MaxExpandedBytes || output.Length + read > Limits.MaxFileBytes ||
                    output.Length + read > entry.Length)
                    return Reject(details, "Фактический размер архива превышает заявленный или допустимый.");
                output.Write(buffer, 0, read);
            }
            if (output.Length != entry.Length)
                return Reject(details, "Размер содержимого архива не совпадает с заявленным.");
            if (IsProjectFile(name) || IsCSharpFile(name))
                contents.Add(name, output.ToArray());
        }

        var projects = contents.Keys.Where(IsProjectFile).OrderBy(n => n).ToArray();
        if (projects.Length == 0)
            return Reject(details, "Не найден файл .csproj.");
        var sources = contents.Keys.Where(IsCSharpFile).ToArray();
        foreach (string project in projects)
        {
            if (!ValidProject(contents[project]))
                return Reject(details, $"Некорректный XML проекта: {project}.");
            string prefix = project[..(project.LastIndexOf('/') + 1)];
            if (!sources.Any(s => s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && IsSource(contents[s])))
                return Reject(details, $"Для проекта {project} не найден непустой .cs-исходник.");
            details.Add($"Найден корректный XML проекта и исходник: {project}.");
        }
        return true;
    }

    private static bool ValidProject(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = Limits.MaxFileBytes
            });
            return XDocument.Load(reader).Root?.Name.LocalName == "Project";
        }
        catch (XmlException)
        {
            return false;
        }
    }

    private static bool IsSource(byte[] bytes)
    {
        try
        {
            string text = Utf8.GetString(bytes).TrimStart('\uFEFF');
            return !string.IsNullOrWhiteSpace(text) && !text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'));
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static bool IsProjectFile(string name) =>
        !Ignored(name) && name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase);

    private static bool IsCSharpFile(string name) =>
        !Ignored(name) && name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    private static bool Ignored(string name) => name.Split('/').Any(p =>
        p.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
        p.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
        p is ".git" or "__MACOSX" || p.StartsWith("._", StringComparison.Ordinal));

    private static bool Reject(List<string> details, string reason)
    {
        details.Add(reason);
        return false;
    }
}
