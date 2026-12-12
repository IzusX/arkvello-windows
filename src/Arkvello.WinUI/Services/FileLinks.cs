using System.Runtime.InteropServices;

namespace Arkvello.Services;

internal static class FileLinks
{
    public static (FileLinkKind Kind, string Target) Read(string path)
    {
        var target = new System.Text.StringBuilder(16384);
        FileLinkKind kind = default;
        Marshal.ThrowExceptionForHR(NativeApi.av_fs_link_target(path, ref kind, target, (uint)target.Capacity, null));
        return (kind, target.ToString());
    }

    public static void Retarget(string path, FileLinkKind kind, string expected, string target)
    {
        if (kind == FileLinkKind.Hard || string.IsNullOrWhiteSpace(target))
            throw new ArgumentException("Укажите цель ссылки.");
        if (kind == FileLinkKind.Wsl)
        {
            if (target.Contains('\\')) throw new ArgumentException("Для ссылки WSL используйте путь Linux.");
        }
        else
        {
            target = Path.GetFullPath(target, Path.GetDirectoryName(path)!);
            if (string.Equals(path, target, StringComparison.OrdinalIgnoreCase)) throw new IOException("Ссылка не может указывать на себя.");
            if (kind == FileLinkKind.Junction && !Directory.Exists(target)) throw new DirectoryNotFoundException(target);
            if (kind == FileLinkKind.SymbolicFile ? Directory.Exists(target) : File.Exists(target))
                throw new IOException("Выбранный тип ссылки не соответствует цели.");
        }
        var current = new System.Text.StringBuilder(expected);
        Marshal.ThrowExceptionForHR(NativeApi.av_fs_link_target(path, ref kind, current, (uint)current.Capacity, target));
    }

    public static void Create(string path, string target, FileLinkKind kind)
    {
        path = Path.GetFullPath(path);
        string parent = Path.GetDirectoryName(path) ?? throw new IOException("Укажите имя создаваемой ссылки.");
        FileSystemOperations.ValidateName(Path.GetFileName(path));
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException("Папка ссылки не найдена: " + parent);
        if (File.Exists(path) || Directory.Exists(path)) throw new IOException("По пути ссылки уже существует файл или папка.");
        bool isDirectory = kind is FileLinkKind.SymbolicFolder or FileLinkKind.Junction;
        if (string.IsNullOrWhiteSpace(target)) throw new ArgumentException("Укажите цель ссылки.");
        if (kind == FileLinkKind.Wsl)
        {
            if (target.IndexOfAny(['\\', '\0']) >= 0) throw new ArgumentException("Для ссылки WSL используйте путь Linux.");
        }
        else
        {
            string resolved = Path.GetFullPath(target, parent);
            if (resolved.Equals(path, StringComparison.OrdinalIgnoreCase)) throw new IOException("Ссылка не может указывать на себя.");
            if (kind is FileLinkKind.Junction or FileLinkKind.Hard) target = resolved;
            if (kind == FileLinkKind.Junction && !Directory.Exists(target))
                throw new DirectoryNotFoundException("Папка назначения точки соединения не найдена.");
            if (kind == FileLinkKind.Hard && !File.Exists(target))
                throw new FileNotFoundException("Файл назначения жёсткой ссылки не найден.", target);
            if (isDirectory ? File.Exists(resolved) : Directory.Exists(resolved))
                throw new IOException("Выбранный тип ссылки не соответствует цели.");
        }

        string staging = Path.Combine(parent, ".arkvello-" + Guid.NewGuid().ToString("N"));
        FileSystemOperations.Create(parent, Path.GetFileName(staging), folder: true);
        string prepared = Path.Combine(staging, "link");
        try
        {
            Marshal.ThrowExceptionForHR(NativeApi.av_fs_create_link(prepared, target, (uint)kind));
            if (isDirectory) Directory.Move(prepared, path);
            else File.Move(prepared, path);
        }
        finally
        {
            try
            {
                if (isDirectory)
                {
                    if (Directory.Exists(prepared) || new DirectoryInfo(prepared).LinkTarget != null) Directory.Delete(prepared);
                }
                else File.Delete(prepared);
                Directory.Delete(staging);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
