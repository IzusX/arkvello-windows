namespace Arkvello.Services;

internal sealed record ClipboardItem(string RelativePath, bool Directory, ulong? Size = null);

internal static class ArchiveClipboard
{
    public static ClipboardItem[] Describe(IEnumerable<ArchiveEntry> entries, string prefix, ArchiveJob job)
    {
        var tree = new Dictionary<string, ClipboardItem>(StringComparer.OrdinalIgnoreCase);
        var explicitPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            job.ThrowIfCancellationRequested();
            string path = entry.Path.Replace('\\', '/');
            if (!path.StartsWith(prefix, StringComparison.Ordinal))
                throw new InvalidDataException("Выбранный элемент находится вне открытой папки архива.");
            string relative = path[prefix.Length..];
            if (entry.IsDirectory && relative.EndsWith('/')) relative = relative[..^1];
            relative = relative.Replace('/', '\\');
            if (!IsRelativePath(relative))
                throw new InvalidDataException("Имя элемента нельзя сохранить в Windows: " + entry.Path);
            if (!explicitPaths.Add(relative))
                throw new InvalidDataException("В архиве есть совпадающие имена: " + entry.Path);
            Remember(new(relative, entry.IsDirectory, entry.Size));
            for (string? parent = Path.GetDirectoryName(relative); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                Remember(new(parent, true));
        }
        return [.. tree.Values];

        void Remember(ClipboardItem item)
        {
            if (tree.TryAdd(item.RelativePath, item)) return;
            var other = tree[item.RelativePath];
            if (item.RelativePath != other.RelativePath || !item.Directory || !other.Directory)
                throw new InvalidDataException("В архиве есть совпадающие имена: " + item.RelativePath);
        }
    }

    public static bool IsRelativePath(string? path)
    {
        if (string.IsNullOrEmpty(path) || Path.IsPathRooted(path) || path.Contains('/')) return false;
        try { foreach (string part in path.Split('\\')) FileSystemOperations.ValidateName(part); }
        catch (ArgumentException) { return false; }
        return true;
    }

    public static string[] RootItems(string folder, IEnumerable<ClipboardItem> tree) =>
        tree.Where(item => !item.RelativePath.Contains('\\')).Select(item => Path.Combine(folder, item.RelativePath)).ToArray();

    public static void Verify(string folder, ClipboardItem[] tree, ArchiveJob job)
    {
        var actual = ReadTree(folder, tree, job);
        if (actual.Count != tree.Length || actual.Any(item => !item.Directory && item.Size is ulong size &&
            (ulong)new FileInfo(Path.Combine(folder, item.RelativePath)).Length != size))
            throw new IOException("Результат извлечения не соответствует выбранным элементам.");
    }

    public static void Delete(string folder, ClipboardItem[] tree, ArchiveJob? job = null)
    {
        // Check the whole tree before deleting anything. Files added outside
        // the copy operation or directory links are never walked or removed.
        var actual = ReadTree(folder, tree, job);
        foreach (var item in actual.OrderByDescending(item => item.RelativePath.Length))
        {
            string path = Path.Combine(folder, item.RelativePath);
            if (item.Directory) Directory.Delete(path);
            else
            {
                using var working = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Delete);
                var attributes = File.GetAttributes(path);
                if (attributes.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
                File.Delete(path);
            }
        }
        Directory.Delete(folder);
    }

    private static List<ClipboardItem> ReadTree(string folder, ClipboardItem[] tree, ArchiveJob? job)
    {
        var expected = tree.ToDictionary(item => item.RelativePath, StringComparer.Ordinal);
        var discovered = new List<ClipboardItem>();
        var pending = new Stack<string>();
        pending.Push(folder);
        while (pending.TryPop(out string? current))
        {
            if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("В папке копий обнаружена ссылка.");
            foreach (string path in Directory.EnumerateFileSystemEntries(current))
            {
                job?.ThrowIfCancellationRequested();
                var attributes = File.GetAttributes(path);
                string relative = Path.GetRelativePath(folder, path);
                if (!expected.TryGetValue(relative, out var item) || attributes.HasFlag(FileAttributes.ReparsePoint) ||
                    item.Directory != attributes.HasFlag(FileAttributes.Directory))
                    throw new IOException("В папке копий обнаружен неожиданный элемент: " + relative);
                discovered.Add(item);
                if (item.Directory) pending.Push(path);
            }
        }
        return discovered;
    }
}
