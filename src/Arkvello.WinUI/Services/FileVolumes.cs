using System.Globalization;

namespace Arkvello.Services;

internal sealed record VolumeSet(string OutputName, string[] Parts, ulong Bytes);

internal static class FileVolumes
{
    public static string PartName(string file, int index, int total) =>
        file + "." + index.ToString("D" + Math.Max(3, total.ToString(CultureInfo.InvariantCulture).Length), CultureInfo.InvariantCulture);

    public static int Count(ulong bytes, ulong[] sizes)
    {
        if (sizes.Length == 0 || sizes.Contains(0UL)) throw new ArgumentException("Укажите положительный размер частей.");
        for (int i = 0; i < sizes.Length; i++)
        {
            if (bytes <= sizes[i]) return i + 1;
            bytes -= sizes[i];
        }
        ulong count = (bytes - 1) / sizes[^1] + 1;
        if (count >= (1 << 29) - (ulong)sizes.Length) throw new IOException("Слишком много частей.");
        return sizes.Length + (int)count;
    }

    public static ArchiveResult Split(string source, string destination, ulong[] sizes, int expectedCount, ArchiveJob job)
    {
        using var input = File.OpenRead(source);
        ulong total = (ulong)input.Length;
        int parts = Count(total, sizes);
        if (parts < 2) throw new IOException("Размер первой части должен быть меньше размера файла.");
        if (parts != expectedCount) throw new IOException("Размер исходного файла изменился. Откройте диалог разбиения снова.");
        Directory.CreateDirectory(destination);
        string file = Path.GetFileName(source);
        string Name(int index) => PartName(file, index, parts);
        string staging = Path.Combine(destination, ".arkvello-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        int written = 0;
        int published = 0;
        bool preserve = false;
        ulong completed = 0;
        byte[] buffer = new byte[1024 * 1024];
        try
        {
            for (int i = 1; i <= parts; i++)
            {
                job.ThrowIfCancellationRequested();
                string path = Path.Combine(destination, Name(i));
                if (File.Exists(path) || Directory.Exists(path)) throw new IOException("Часть уже существует: " + path);
            }
            for (int i = 1; i <= parts; i++)
            {
                string name = Name(i);
                using var output = new FileStream(Path.Combine(staging, name), FileMode.CreateNew, FileAccess.Write);
                written = i;
                ulong size = Math.Min(sizes[Math.Min(i - 1, sizes.Length - 1)], total - completed);
                Copy(input, output, size, ref completed, total, name, buffer, job);
            }
            job.ThrowIfCancellationRequested();
            for (int i = 1; i <= parts; i++)
            {
                string name = Name(i);
                File.Move(Path.Combine(staging, name), Path.Combine(destination, name));
                published++;
            }
            return new(0, job.Issues);
        }
        catch (Exception error) when (published > 0 && error is IOException or UnauthorizedAccessException)
        {
            try
            {
                for (int i = published; i > 0; i--)
                {
                    string name = Name(i);
                    File.Move(Path.Combine(destination, name), Path.Combine(staging, name));
                }
            }
            catch (Exception rollback) when (rollback is IOException or UnauthorizedAccessException)
            {
                preserve = true;
                throw new IOException("Проверьте папку назначения и временные части: " + staging,
                    new AggregateException(error, rollback));
            }
            throw;
        }
        finally
        {
            if (!preserve) Clean(staging, Enumerable.Range(1, written).Select(Name));
        }
    }

    public static VolumeSet FindParts(string first, ArchiveJob job)
    {
        string directory = Path.GetDirectoryName(first)!;
        string name = Path.GetFileName(first);
        int start = name.Length;
        char firstSuffix = name[^1];
        bool letters = firstSuffix is 'a' or 'A';
        char minimum = letters ? firstSuffix : '0';
        char maximum = letters ? (char)(minimum + 25) : '9';
        if (!letters && firstSuffix is not ('0' or '1'))
            throw new IOException("Выберите первую часть файла.");
        start--;
        while (start > 0 && (letters ? char.ToUpperInvariant(name[start - 1]) == 'A' : name[start - 1] == '0')) start--;
        if (name.Length - start < 2 || !letters && (start == 0 || name[start - 1] != '.'))
            throw new IOException("Выберите первую часть файла.");
        string prefix = name[..start];
        string output = prefix.TrimEnd('.');
        if (output.Length == 0) output = "file";

        var suffix = name[start..].ToCharArray();
        var parts = new List<string>();
        ulong bytes = 0;
        int skipPosition = 0;
        while (true)
        {
            job.ThrowIfCancellationRequested();
            string path = Path.Combine(directory, prefix + new string(suffix));
            if (!File.Exists(path)) break;
            parts.Add(path);
            bytes = checked(bytes + (ulong)new FileInfo(path).Length);

            int position = suffix.Length - 1;
            while (position >= 0 && char.ToUpperInvariant(suffix[position]) == char.ToUpperInvariant(maximum))
                suffix[position--] = minimum;
            if (position < 0)
            {
                if (letters) break;
                suffix = ['1', .. suffix];
                skipPosition = -1;
            }
            else if (++suffix[position] == maximum && position == skipPosition)
            {
                string sequential = Path.Combine(directory, prefix + new string(suffix));
                if (position != 0 || !File.Exists(sequential))
                {
                    suffix = [.. suffix, minimum, minimum];
                    skipPosition++;
                }
            }
        }
        if (parts.Count < 2 || bytes == 0) throw new IOException("Нужно минимум две последовательные части с данными.");
        if (!letters && ulong.TryParse(suffix, CultureInfo.InvariantCulture, out ulong missing))
        {
            foreach (string candidate in Directory.EnumerateFiles(directory, prefix + "*"))
            {
                job.ThrowIfCancellationRequested();
                string leaf = Path.GetFileName(candidate);
                if (leaf.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                    ulong.TryParse(leaf.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out ulong number) &&
                    number > missing)
                    throw new IOException("Не найдена часть: " + prefix + new string(suffix));
            }
        }
        return new(FileSystemOperations.ValidateName(output), [.. parts], bytes);
    }

    public static ArchiveResult Combine(VolumeSet volumes, string destination, ArchiveJob job)
    {
        Directory.CreateDirectory(destination);
        string path = Path.Combine(destination, volumes.OutputName);
        if (File.Exists(path) || Directory.Exists(path)) throw new IOException("Файл назначения уже существует: " + path);
        string staging = Path.Combine(destination, ".arkvello-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        string file = Path.Combine(staging, volumes.OutputName);
        try
        {
            byte[] buffer = new byte[1024 * 1024];
            ulong completed = 0;
            using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write))
            {
                foreach (string part in volumes.Parts)
                {
                    job.ThrowIfCancellationRequested();
                    using var input = File.OpenRead(part);
                    Copy(input, output, (ulong)input.Length, ref completed, volumes.Bytes, part, buffer, job);
                }
            }
            if (completed != volumes.Bytes) throw new IOException("Размер частей изменился. Повторите операцию.");
            job.ThrowIfCancellationRequested();
            File.Move(file, path);
            return new(0, job.Issues);
        }
        finally { Clean(staging, [volumes.OutputName]); }
    }

    private static void Copy(Stream input, Stream output, ulong bytes, ref ulong completed,
        ulong total, string name, byte[] buffer, ArchiveJob job)
    {
        job.ReportFileProgress(completed, total, name);
        while (bytes > 0)
        {
            job.ThrowIfCancellationRequested();
            int count = input.Read(buffer, 0, (int)Math.Min(bytes, (ulong)buffer.Length));
            if (count == 0) throw new EndOfStreamException("Файл изменился во время чтения: " + name);
            output.Write(buffer, 0, count);
            completed += (uint)count;
            bytes -= (uint)count;
            job.ReportFileProgress(completed, total, name);
        }
    }

    private static void Clean(string staging, IEnumerable<string> names)
    {
        try
        {
            foreach (string name in names) File.Delete(Path.Combine(staging, name));
            Directory.Delete(staging);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
