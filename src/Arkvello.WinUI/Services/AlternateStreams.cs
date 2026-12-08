using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Arkvello.Services;

internal sealed record AlternateStream(string Name, long Size)
{
    public override string ToString() => $"{Name}    {Size:N0} Б";
}

internal static class AlternateStreams
{
    private const int EndOfFile = 38;

    public static AlternateStream[] Read(string path, ArchiveJob job)
    {
        path = ValidateBase(path);
        using var search = FindFirstStreamW(path, 0, out var item, 0);
        if (search.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            if (error == EndOfFile) return [];
            throw new Win32Exception(error, "Не удалось получить потоки файла или папки.");
        }
        var streams = new List<AlternateStream>();
        do
        {
            job.ThrowIfCancellationRequested();
            const string type = ":$DATA";
            if (item.Name.StartsWith(':') && item.Name.EndsWith(type, StringComparison.OrdinalIgnoreCase) && item.Name.Length > type.Length + 1)
                streams.Add(new(item.Name[1..^type.Length], item.Size));
        } while (FindNextStreamW(search, out item));
        int last = Marshal.GetLastWin32Error();
        if (last != EndOfFile) throw new Win32Exception(last);
        return streams.OrderBy(stream => stream.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public static void Create(string file, string name, string? content, ArchiveJob job)
    {
        job.ThrowIfCancellationRequested();
        string destination = StreamPath(file, name);
        if (content == null)
        {
            using var empty = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
        }
        else CopyNew(content, destination, job);
    }

    public static void Export(string file, string name, string destination, ArchiveJob job)
    {
        FileSystemOperations.ValidateName(Path.GetFileName(destination));
        CopyNew(StreamPath(file, name), destination, job);
    }

    public static void Delete(string file, string name)
    {
        if (!DeleteFileW(StreamPath(file, name))) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public static void Rename(string file, string oldName, string newName)
    {
        ValidateName(newName);
        Marshal.ThrowExceptionForHR(NativeApi.av_fs_rename_stream(StreamPath(file, oldName), newName));
    }

    private static void CopyNew(string source, string destination, ArchiveJob job)
    {
        if (!Path.IsPathFullyQualified(destination)) throw new ArgumentException("Укажите полный путь назначения.");
        bool created = false;
        try
        {
            using var input = File.OpenRead(source);
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            created = true;
            ulong total = (ulong)input.Length;
            byte[] buffer = new byte[1024 * 1024];
            int count;
            while ((count = input.Read(buffer)) > 0)
            {
                job.ThrowIfCancellationRequested();
                output.Write(buffer, 0, count);
                job.ReportFileProgress((ulong)output.Position, total, source);
            }
            job.ThrowIfCancellationRequested();
        }
        catch
        {
            if (created) _ = DeleteFileW(destination);
            throw;
        }
    }

    private static string StreamPath(string file, string name)
    {
        ValidateName(name);
        return ValidateBase(file) + ":" + name + ":$DATA";
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.AsSpan().ContainsAny(Path.GetInvalidFileNameChars()))
            throw new ArgumentException("Укажите имя именованного потока данных.");
    }

    private static string ValidateBase(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("Укажите полный путь.");
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (path.AsSpan(Path.GetPathRoot(path)!.Length).Contains(':'))
            throw new ArgumentException("Выберите файл или папку.");
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new NotSupportedException("Для работы с потоками откройте цель ссылки напрямую.");
        return path.StartsWith("\\\\?\\", StringComparison.Ordinal) ? path :
            path.StartsWith("\\\\", StringComparison.Ordinal) ? "\\\\?\\UNC\\" + path[2..] : "\\\\?\\" + path;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FindStreamData
    {
        public long Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)]
        public string Name;
    }

    private sealed class FindStreamHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        private FindStreamHandle() : base(true) { }
        protected override bool ReleaseHandle() => FindClose(handle);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern FindStreamHandle FindFirstStreamW(string path, int infoLevel, out FindStreamData data, uint flags);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindNextStreamW(FindStreamHandle search, out FindStreamData data);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr search);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteFileW(string path);
}
