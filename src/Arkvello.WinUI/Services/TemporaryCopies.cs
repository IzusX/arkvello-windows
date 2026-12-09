using System.Text.Json;
using System.Text.Json.Serialization;

namespace Arkvello.Services;

internal sealed record TemporaryCopy(Guid Id, string Path, string Name, string Source, bool Recovery, DateTimeOffset Created,
    ClipboardItem[]? ClipboardTree = null, bool Drag = false)
{
    [JsonIgnore]
    public string Folder => ClipboardTree == null ? System.IO.Path.GetDirectoryName(Path)! : Path;
    public override string ToString() =>
        $"{Name} · {(Drag ? "Перетаскивание" : ClipboardTree != null ? "Буфер обмена" : Recovery ? "Восстановление" : "Просмотр")} · {Created.ToLocalTime():g}";
}

internal sealed class TemporaryCopies(string catalog)
{
    public IDisposable Track(ArchiveTemporaryFile file, string name, string source, bool recovery) =>
        Track(new(Guid.ParseExact(Path.GetFileName(file.DirectoryPath), "N"), file.Path, name, source, recovery, DateTimeOffset.UtcNow));

    public IDisposable TrackClipboard(string directory, ClipboardItem[] tree, string name, string source, bool drag = false) =>
        Track(new(Guid.ParseExact(Path.GetFileName(directory), "N"), directory, name, source, false, DateTimeOffset.UtcNow, tree, drag));

    private IDisposable Track(TemporaryCopy entry)
    {
        Directory.CreateDirectory(catalog);
        string path = RecordPath(entry.Id);
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
        try
        {
            JsonSerializer.Serialize(stream, entry);
            stream.Flush(flushToDisk: true);
            return new ActiveCopy(stream, entry.Folder, path);
        }
        catch { stream.Dispose(); throw; }
    }

    public TemporaryCopy[] Read(ArchiveJob job)
    {
        if (!Directory.Exists(catalog)) return [];
        var entries = new List<TemporaryCopy>();
        foreach (string path in Directory.EnumerateFiles(catalog, "*.json"))
        {
            job.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out Guid id)) continue;
            try
            {
                using var record = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var entry = JsonSerializer.Deserialize<TemporaryCopy>(record);
                if (IsValid(entry, id) && Directory.Exists(entry!.Folder)) entries.Add(entry);
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException) { }
        }
        return entries.OrderByDescending(entry => entry.Created).ToArray();
    }

    public void Delete(TemporaryCopy entry)
    {
        string recordPath = RecordPath(entry.Id);
        // A viewer, editor or another instance can still be using this record.
        using (var record = File.Open(recordPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var stored = JsonSerializer.Deserialize<TemporaryCopy>(record);
            if (stored == null || !IsValid(entry, entry.Id) || (stored with { ClipboardTree = null }) != (entry with { ClipboardTree = null }) ||
                !(stored.ClipboardTree ?? []).SequenceEqual(entry.ClipboardTree ?? []))
                throw new IOException("Запись о временной копии изменилась. Откройте список заново.");
            CheckOrdinaryPath(entry.Folder, directory: true);
            if (entry.ClipboardTree is { } tree) ArchiveClipboard.Delete(entry.Folder, tree);
            else DeleteWorkingFile(entry);
        }
        File.Delete(recordPath);
    }

    private static void DeleteWorkingFile(TemporaryCopy entry)
    {
        string journal = Path.Combine(entry.Folder, "recovery.json");
        string pending = journal + ".new";
        foreach (string path in Directory.EnumerateFileSystemEntries(entry.Folder))
        {
            if (path != entry.Path && (!entry.Recovery || path != journal && path != pending))
                throw new IOException("В папке есть дополнительные файлы. Откройте её в Проводнике.");
            CheckOrdinaryPath(path, directory: false);
        }
        if (File.Exists(entry.Path))
        {
            // Deny reads and writes while deleting. A file open in the
            // external application keeps its working copy and journal.
            using var working = File.Open(entry.Path, FileMode.Open, FileAccess.Read, FileShare.Delete);
            File.Delete(entry.Path);
        }
        if (entry.Recovery)
        {
            File.Delete(pending);
            File.Delete(journal);
        }
        Directory.Delete(entry.Folder);
    }

    private string RecordPath(Guid id) => Path.Combine(catalog, id.ToString("N") + ".json");

    private sealed class ActiveCopy(FileStream stream, string folder, string record) : IDisposable
    {
        public void Dispose()
        {
            stream.Dispose();
            if (Directory.Exists(folder)) return;
            try { File.Delete(record); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool IsValid(TemporaryCopy? entry, Guid id)
    {
        if (entry?.Path is not { Length: > 0 } path || entry.Id != id || !Path.IsPathFullyQualified(path)) return false;
        if (entry.ClipboardTree is { } tree)
            return !entry.Recovery && Path.GetFileName(path) == id.ToString("N") && tree.Length > 0 &&
                tree.All(item => item != null && ArchiveClipboard.IsRelativePath(item.RelativePath));
        string leaf = Path.GetFileName(path);
        return Path.GetFileName(entry.Folder) == id.ToString("N") &&
            (leaf == "item" || leaf.StartsWith("item.", StringComparison.Ordinal)) &&
            leaf.Length <= 36 && leaf.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }

    private static void CheckOrdinaryPath(string path, bool directory)
    {
        for (string? part = path; part != null; part = Path.GetDirectoryName(part))
        {
            var attributes = File.GetAttributes(part);
            if (attributes.HasFlag(FileAttributes.ReparsePoint) ||
                attributes.HasFlag(FileAttributes.Directory) != (directory || part != path))
                throw new IOException("В пути временной копии обнаружена ссылка или неожиданный тип элемента.");
        }
    }
}
