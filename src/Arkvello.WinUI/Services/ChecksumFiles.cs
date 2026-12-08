namespace Arkvello.Services;

internal static class ChecksumFiles
{
    public static ArchiveResult Create(string destination, string[] paths, ArchiveJob job)
    {
        var request = new ArchiveWriteRequest(destination, "Hash", paths,
            new Dictionary<string, string> { ["m"] = "SHA256" }, []);
        return ArchiveWriting.Run(request, job);
    }

    public static ArchiveResult Verify(string manifest, ArchiveJob job)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(manifest))!;
        var opened = NativeArchive.Open(manifest, job, checksum: true);
        using var archive = opened.Archive;
        if (archive == null || !opened.Result.Succeeded) return opened.Result;
        IReadOnlyList<ArchiveEntry> entries;
        try { entries = archive.ReadEntries(job); }
        catch (System.Runtime.InteropServices.COMException error) { return new(error.HResult, job.Issues); }
        if (entries.Count == 0) throw new InvalidDataException("В файле нет контрольных сумм.");
        foreach (var entry in entries) ValidateTarget(folder, entry.Path, entry.IsDirectory, job);
        return archive.Extract(entries.Select(entry => entry.Index), folder, job, test: true);
    }

    private static void ValidateTarget(string root, string name, bool directory, ArchiveJob job)
    {
        string[] parts = name.Split(['/', '\\']);
        if (directory && parts[^1].Length == 0) parts = parts[..^1];
        string target = root;
        foreach (string part in parts)
        {
            job.ThrowIfCancellationRequested();
            try { FileSystemOperations.ValidateName(part); }
            catch (ArgumentException error)
            {
                throw new InvalidDataException("В файле контрольных сумм указан недопустимый путь.", error);
            }
            target = Path.Combine(target, part);
            try
            {
                if (File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("Файл контрольных сумм ссылается на ссылку или точку подключения: " + name);
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                // The native handler reports missing files and continues.
            }
        }
    }
}
