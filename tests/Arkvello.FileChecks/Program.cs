using System.Text.Json;
using System.Diagnostics;
using Arkvello.Services;

string repo = Path.GetFullPath(args.Length > 0 ? args[0] : ".");
string root = Path.Combine(repo, "build", "file-checks-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var checks = new List<object>();
void Check(string name, bool passed)
{
    checks.Add(new { name, passed }); Console.WriteLine($"{(passed ? "PASS" : "FAIL")} {name}");
    File.WriteAllText(Path.Combine(root, "checks.json"), JsonSerializer.Serialize(new { root, checks }, new JsonSerializerOptions { WriteIndented = true }));
    if (!passed) throw new Exception(name);
}
void Reject(string name, Action action)
{
    try { action(); } catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException or System.ComponentModel.Win32Exception) { Check(name, true); return; }
    Check(name, false);
}
void VerifyVolumes()
{
    string source = Path.Combine(Folder("volume-source"), "данные [1].bin");
    byte[] data = new byte[2_500_000];
    new Random(7).NextBytes(data);
    File.WriteAllBytes(source, data);
    string parts = Folder("volumes");
    string output = Folder("joined");
    string prefix = Path.Combine(parts, Path.GetFileName(source));
    ulong[] sizes = [400_000, 1_000_000];
    using var job = new ArchiveJob(_ => new());
    Check("split repeats the last size and reports the expected part count", FileVolumes.Count((ulong)data.Length, sizes) == 4 &&
        FileVolumes.Split(source, parts, sizes, 4, job).Succeeded &&
        Enumerable.Range(1, 4).Select(index => new FileInfo(prefix + $".{index:D3}").Length)
            .SequenceEqual([400_000, 1_000_000, 1_000_000, 100_000]));
    string first = prefix + ".001";
    var sequence = FileVolumes.FindParts(first, job);
    Check("combine restores exact bytes and keeps the original parts",
        FileVolumes.Combine(sequence, output, job).Succeeded &&
        File.ReadAllBytes(Path.Combine(output, Path.GetFileName(source))).SequenceEqual(data) &&
        Directory.GetFiles(parts).Length == 4);
    Reject("combine refuses to overwrite an existing destination", () => FileVolumes.Combine(sequence, output, job));
    Reject("split refuses to overwrite existing numbered parts", () => FileVolumes.Split(source, parts, sizes, 4, job));
    Check("a split collision preserves all existing parts and cleans staging", Directory.GetFileSystemEntries(parts).Length == 4);
    File.Move(prefix + ".003", prefix + ".saved");
    Reject("combine detects a missing intermediate volume", () => FileVolumes.FindParts(first, job));
    Reject("combine rejects selecting a part after the first", () => FileVolumes.FindParts(prefix + ".002", job));
    string lettered = Folder("lettered");
    File.WriteAllText(Path.Combine(lettered, "volume.aa"), "foo");
    File.WriteAllText(Path.Combine(lettered, "volume.ab"), "bar");
    var letters = FileVolumes.FindParts(Path.Combine(lettered, "volume.aa"), job);
    Check("combine supports lettered parts", FileVolumes.Combine(letters, output, job).Succeeded &&
        File.ReadAllText(Path.Combine(output, "volume")) == "foobar");
    string cancelled = Folder("cancelled-volumes");
    ArchiveJob? cancelCurrent = null;
    using var cancel = new ArchiveJob(e =>
    {
        if (e.Kind == ArchiveEventKind.Progress && e.Completed > 0) cancelCurrent!.Cancel();
        return new();
    });
    cancelCurrent = cancel;
    try { FileVolumes.Split(source, cancelled, sizes, 4, cancel); Check("split reports cancellation", false); }
    catch (OperationCanceledException)
    {
        Check("split cancellation publishes no parts and keeps the source", !Directory.EnumerateFileSystemEntries(cancelled).Any() &&
            File.ReadAllBytes(source).SequenceEqual(data));
    }
}
string Folder(string name) => Directory.CreateDirectory(Path.Combine(root, name)).FullName;
void VerifyFileMetadata()
{
    string parent = Folder("links-and-streams");
    string target = Path.Combine(parent, "файл Ω.txt");
    string link = Path.Combine(parent, "hard.txt");
    File.WriteAllText(target, "file contents");
    FileLinks.Create(link, target, FileLinkKind.Hard);
    File.WriteAllText(link, "shared bytes");
    Check("hard link shares writes with its exact Unicode target", File.ReadAllText(target) == "shared bytes");
    try { FileLinks.Create(target, link, FileLinkKind.Hard); Check("existing file never changes into a link", false); }
    catch (IOException) { Check("existing file never changes into a link", File.ReadAllText(target) == "shared bytes"); }

    string folder = Directory.CreateDirectory(Path.Combine(parent, "папка Ω")).FullName;
    string junction = Path.Combine(parent, "junction");
    File.WriteAllText(Path.Combine(folder, "child.txt"), "via junction");
    FileLinks.Create(junction, folder, FileLinkKind.Junction);
    Check("junction opens the intended folder and publishes without staging artifacts",
        File.ReadAllText(Path.Combine(junction, "child.txt")) == "via junction" &&
        new DirectoryInfo(junction).LinkTarget != null && !Directory.EnumerateDirectories(parent, ".arkvello-*").Any());
    var previous = FileLinks.Read(junction);
    var second = Directory.CreateDirectory(Path.Combine(parent, "вторая")).FullName;
    File.WriteAllText(Path.Combine(second, "child.txt"), "second");
    FileLinks.Retarget(junction, previous.Kind, previous.Target, second);
    Check("retargeting a junction preserves both targets", previous.Kind == FileLinkKind.Junction &&
        File.ReadAllText(Path.Combine(junction, "child.txt")) == "second" && File.ReadAllText(Path.Combine(folder, "child.txt")) == "via junction");
    try { FileLinks.Retarget(junction, previous.Kind, previous.Target, folder); Check("stale target rejected", false); }
    catch (Exception) when (FileLinks.Read(junction).Target == second) { Check("stale target rejected", true); }
    Directory.Delete(junction);
    Check("removing the junction leaves its original target", File.Exists(Path.Combine(folder, "child.txt")));
    foreach (var (kind, destination, linkTarget) in new[]
    {
        (FileLinkKind.SymbolicFile, "symbolic-file", Path.GetFileName(target)),
        (FileLinkKind.SymbolicFolder, "symbolic-folder", Path.GetFileName(folder)),
        (FileLinkKind.Wsl, "wsl-link", "relative/path")
    })
    {
        string path = Path.Combine(parent, destination);
        try { FileLinks.Create(path, linkTarget, kind); }
        catch (Exception error) when ((error.HResult & 0xFFFF) is 5 or 50 or 1314)
        {
            Check($"{kind} reports unavailable Windows permission and removes staging (0x{error.HResult:X8})",
                !Directory.EnumerateDirectories(parent, ".arkvello-*").Any());
            continue;
        }
        Check($"{kind} creates and publishes the requested reparse point",
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 &&
            (kind == FileLinkKind.Wsl || File.ReadAllText(kind == FileLinkKind.SymbolicFile ? path : Path.Combine(path, "child.txt")) ==
                (kind == FileLinkKind.SymbolicFile ? "shared bytes" : "via junction")));
        if (kind == FileLinkKind.SymbolicFolder) Directory.Delete(path);
        else File.Delete(path);
    }

    string streamData = Path.Combine(parent, "поток Ω.txt");
    string exported = Path.Combine(parent, "exported.txt");
    File.WriteAllText(streamData, "alternate bytes");
    using var job = new ArchiveJob(_ => new());
    Check("unnamed default data stream stays out of the named stream listing", AlternateStreams.Read(target, job).Length == 0);
    AlternateStreams.Create(target, "комментарий", streamData, job);
    AlternateStreams.Create(target, "пустой", null, job);
    AlternateStreams.Create(folder, "folder-note", streamData, job);
    Check("enumeration reports Unicode named streams on files and directories",
        AlternateStreams.Read(target, job).Any(stream => stream is { Name: "комментарий", Size: 15 }) &&
        AlternateStreams.Read(target, job).Any(stream => stream is { Name: "пустой", Size: 0 }) &&
        AlternateStreams.Read(folder, job).Single() is { Name: "folder-note", Size: 15 });
    AlternateStreams.Export(target, "комментарий", exported, job);
    Check("export reads exact stream bytes without changing base file", File.ReadAllText(exported) == "alternate bytes" &&
        File.ReadAllText(target) == "shared bytes");
    Reject("stream export never overwrites an existing file", () => AlternateStreams.Export(target, "комментарий", exported, job));
    AlternateStreams.Rename(target, "комментарий", " новое Ω");
    Check("renaming a stream preserves its exact bytes and base file", File.ReadAllText(target + ": новое Ω") == "alternate bytes" &&
        AlternateStreams.Read(target, job).Any(stream => stream.Name == " новое Ω") && File.ReadAllText(target) == "shared bytes");
    Reject("unnamed stream cannot be selected for deletion", () => AlternateStreams.Delete(target, ""));
    AlternateStreams.Delete(target, " новое Ω");
    Check("deletion affects only the named alternate stream",
        AlternateStreams.Read(target, job).Single().Name == "пустой" && File.ReadAllText(target) == "shared bytes");
}

ArchiveResult Transfer(string[] paths, string target, bool move = false, int answer = 2)
{
    using var job = new ArchiveJob(e => e.Kind == ArchiveEventKind.Overwrite ? new(answer) : new());
    return FileSystemOperations.Transfer(paths, target, move, job);
}

foreach (string invalid in new[] { "", ".", "..", "a/b", "a\\b", "a:b", "x*", "bad.", "bad ", "NUL.txt", "COM1", "lpt².txt" })
    Reject("invalid leaf: " + invalid, () => FileSystemOperations.ValidateName(invalid));
string input = Folder("исходник Ω");
string text = FileSystemOperations.Create(input, "точный [1].txt", false);
File.WriteAllText(text, "real UTF-8 data Ω");
string child = FileSystemOperations.Create(input, "папка", true);
File.WriteAllText(Path.Combine(child, "inner.txt"), "inside");
Check("create exact Unicode file and folder", File.Exists(text) && Directory.Exists(child));
VerifyHashes();
VerifyVolumes();
VerifyFileMetadata();
Reject("create file never truncates existing data", () => FileSystemOperations.Create(input, "точный [1].txt", false));
Reject("create existing folder reports conflict", () => FileSystemOperations.Create(input, "папка", true));
string renamed = FileSystemOperations.Rename(text, "новое Ω.txt");
Check("rename file preserves bytes", !File.Exists(text) && File.ReadAllText(renamed) == "real UTF-8 data Ω");
string occupied = Path.Combine(input, "occupied.txt"); File.WriteAllText(occupied, "untouched");
Reject("rename collision never overwrites", () => FileSystemOperations.Rename(renamed, "occupied.txt"));
Check("rename conflict keeps both files", File.Exists(renamed) && File.ReadAllText(occupied) == "untouched");
renamed = FileSystemOperations.Rename(renamed, "НОВОЕ Ω.txt");
Check("case-only file rename preserves contents", Path.GetFileName(Directory.GetFiles(input).Single(p => Path.GetFileName(p).Equals("новое Ω.txt", StringComparison.OrdinalIgnoreCase))) == "НОВОЕ Ω.txt" && File.ReadAllText(renamed) == "real UTF-8 data Ω");
child = FileSystemOperations.Rename(child, "папка Ω");
Check("rename directory keeps its children", File.ReadAllText(Path.Combine(child, "inner.txt")) == "inside");
Check("overlapping selection collapses to its parent", FileSystemOperations.NormalizeSelection([child, Path.Combine(child, "inner.txt"), child]).SequenceEqual([child]));
using (var job = new ArchiveJob(_ => new()))
{
    Reject("copy into descendant rejected before mutation", () => FileSystemOperations.Transfer([input], child, false, job));
    Reject("copy onto same file rejected before mutation", () => FileSystemOperations.Transfer([renamed], input, false, job));
    Reject("drive root cannot be a destructive source", () => FileSystemOperations.NormalizeSelection([Path.GetPathRoot(root)!]));
}
DateTime stamp = new(2020, 4, 3, 2, 1, 0, DateTimeKind.Utc);
File.WriteAllText(renamed + ":arkvello-check", "alternate stream");
File.SetLastWriteTimeUtc(renamed, stamp);
string copied = Folder("copy");
Check("upstream copies exact files and recursive directories", Transfer([renamed, child], copied).Succeeded && File.ReadAllText(Path.Combine(copied, Path.GetFileName(renamed))) == File.ReadAllText(renamed) && File.ReadAllText(Path.Combine(copied, Path.GetFileName(child), "inner.txt")) == "inside");
Check("upstream copy preserves modification time and ADS", File.GetLastWriteTimeUtc(Path.Combine(copied, Path.GetFileName(renamed))) == stamp && File.ReadAllText(Path.Combine(copied, Path.GetFileName(renamed)) + ":arkvello-check") == "alternate stream");
foreach (int answer in new[] { 0, 1, 2, 3, 4, 5 })
{
    string target = Folder("conflict-" + answer);
    string destination = Path.Combine(target, Path.GetFileName(renamed)); File.WriteAllText(destination, "old");
    var result = Transfer([renamed], target, answer: answer);
    Check("real copy overwrite answer " + answer, answer switch
    {
        0 or 1 => result.Succeeded && File.ReadAllText(destination) == File.ReadAllText(renamed),
        2 or 3 => result.Succeeded && File.ReadAllText(destination) == "old",
        4 => result.Succeeded && File.ReadAllText(destination) == "old" && Directory.GetFiles(target).Length == 2,
        _ => result.Cancelled && File.ReadAllText(destination) == "old"
    });
}
foreach (int answer in new[] { 1, 3, 4 })
{
    string target = Folder("all-" + answer);
    foreach (string p in new[] { renamed, occupied }) File.WriteAllText(Path.Combine(target, Path.GetFileName(p)), "old");
    int prompts = 0;
    using var job = new ArchiveJob(e => { if (e.Kind == ArchiveEventKind.Overwrite) { prompts++; return new(answer); } return new(); });
    var result = FileSystemOperations.Transfer([renamed, occupied], target, false, job);
    Check("overwrite policy is scoped to job " + answer, result.Succeeded && prompts == 1 && (answer != 4 || Directory.GetFiles(target).Length == 4));
}
string moved = Folder("move");
Check("upstream move retains file bytes and removes source", Transfer([Path.Combine(copied, Path.GetFileName(renamed))], moved, true).Succeeded && !File.Exists(Path.Combine(copied, Path.GetFileName(renamed))) && File.ReadAllText(Path.Combine(moved, Path.GetFileName(renamed))) == File.ReadAllText(renamed));
Check("upstream move retains recursive directory", Transfer([Path.Combine(copied, Path.GetFileName(child))], moved, true).Succeeded && !Directory.Exists(Path.Combine(copied, Path.GetFileName(child))) && File.ReadAllText(Path.Combine(moved, Path.GetFileName(child), "inner.txt")) == "inside");
string skipMove = Folder("move-skip"); File.WriteAllText(Path.Combine(skipMove, Path.GetFileName(renamed)), "old");
Check("skipped move keeps source and destination", Transfer([renamed], skipMove, true).Succeeded && File.Exists(renamed) && File.ReadAllText(Path.Combine(skipMove, Path.GetFileName(renamed))) == "old");
using (var cancelled = new ArchiveJob(_ => new()))
{
    cancelled.Cancel();
    try { FileSystemOperations.Transfer([renamed], copied, false, cancelled); Check("preflight cancel leaves destination untouched", false); }
    catch (OperationCanceledException) { Check("preflight cancel leaves destination untouched", !File.Exists(Path.Combine(copied, Path.GetFileName(renamed)))); }
}
string large = Path.Combine(input, "large.bin");
using (var file = File.Create(large)) { byte[] data = new byte[1024 * 1024]; new Random(71).NextBytes(data); for (int i = 0; i < 96; i++) file.Write(data); }
bool sawProgress = false;
using (var job = new ArchiveJob(e => { if (e.Kind == ArchiveEventKind.Progress && e.Completed > 0) { sawProgress = true; return new(-1); } return new(); }))
{
    var result = FileSystemOperations.Transfer([large], copied, false, job);
    Check("cancel during real upstream copy", result.Cancelled && sawProgress && File.Exists(large));
}
string denied = Path.Combine(input, "locked.txt"); File.WriteAllText(denied, "locked");
using (File.Open(denied, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    Check("sharing denial cannot report clean copy", !Transfer([denied], copied).Succeeded);
using (var paused = new ManualResetEventSlim())
using (var job = new ArchiveJob(e => { if (e.Kind == ArchiveEventKind.Paused) paused.Set(); return new(); }))
{
    job.Pause(true);
    var copying = Task.Run(() => FileSystemOperations.Transfer([occupied], copied, false, job));
    try
    {
        Check("filesystem preflight acknowledges pause", paused.Wait(TimeSpan.FromSeconds(5)) && !copying.IsCompleted);
        job.Pause(false);
        Check("filesystem copy resumes from pause", copying.GetAwaiter().GetResult().Succeeded && File.ReadAllText(Path.Combine(copied, "occupied.txt")) == "untouched");
    }
    finally { job.Cancel(); try { copying.GetAwaiter().GetResult(); } catch (OperationCanceledException) { } }
}
string longParent = Folder("long-path");
for (int i = 0; i < 12; i++) longParent = Directory.CreateDirectory(Path.Combine(longParent, "подпапка-" + i + "-длинный-путь")).FullName;
string longFile = FileSystemOperations.Create(longParent, "файл Ω.txt", false); File.WriteAllText(longFile, "long path content");
Check("upstream copies a real source longer than MAX_PATH", longFile.Length > 260 && Transfer([longFile], copied).Succeeded && File.ReadAllText(Path.Combine(copied, "файл Ω.txt")) == "long path content");
// Destructive checks are confined to a newly owned fixture directory, verified
// before passing its exact leaf to Windows; no user folders or global cleanup.
string deletion = Folder("delete-fixture"); File.WriteAllText(Path.Combine(deletion, "owned.txt"), "owned");
if (!Path.GetFullPath(deletion).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new Exception("Fixture escape");
using (var job = new ArchiveJob(_ => new()))
    Check("Windows permanent delete removes only owned tree", FileSystemOperations.Delete([deletion], false, 0, job).Succeeded && !Directory.Exists(deletion) && File.Exists(renamed));
using (File.Open(denied, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
using (var job = new ArchiveJob(_ => new()))
    Check("Windows deletion sharing denial reports failure", !FileSystemOperations.Delete([denied], false, 0, job).Succeeded && File.Exists(denied));
string keep = Path.Combine(input, "keep.txt"); File.WriteAllText(keep, "keep");
using (var job = new ArchiveJob(_ => new()))
{
    job.Cancel();
    try { FileSystemOperations.Delete([keep], true, 0, job); Check("delete cancel preserves source", false); }
    catch (OperationCanceledException) { Check("delete cancel preserves source", File.Exists(keep)); }
}
Console.WriteLine(root);

void VerifyHashes()
{
    Dictionary<(string Method, string Group), string> Cli(string method, params string[] paths)
    {
        var start = new ProcessStartInfo(Path.Combine(repo, "build", "windows-x64", "7z.exe"))
        {
            WorkingDirectory = input, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in new[] { "h", "-scrc" + method, "-spd", "--" }.Concat(paths.Select(Path.GetFileName)))
            start.ArgumentList.Add(argument!);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30000)) { process.Kill(); throw new TimeoutException("7-Zip hash comparison timed out."); }
        if (process.ExitCode != 0) throw new InvalidOperationException(error.GetAwaiter().GetResult());
        var digests = new Dictionary<(string Method, string Group), string>();
        foreach (string line in output.GetAwaiter().GetResult().Split('\n'))
        {
            int group = line.IndexOf(" for data", StringComparison.Ordinal);
            int separator = line.IndexOf(':');
            if (group > 0 && separator > group)
                digests[(line[..group].Trim(), line[(group + 5)..separator])] = line[(separator + 1)..].Trim();
        }
        return digests;
    }

    foreach (string method in new[] { "CRC32", "CRC64", "XXH64", "MD5", "SHA1", "SHA256", "SHA384", "SHA512", "SHA3-256", "BLAKE2sp", "*" })
    {
        using var job = new ArchiveJob(_ => new());
        var (summary, outcome) = FileSystemOperations.CalculateHashes(input, [text], method, job);
        var expected = Cli(method, text);
        Check("exact Unicode file matches 7-Zip digest for " + method,
            outcome.Succeeded && summary is { Files: 1, Folders: 0 } && summary.FirstFile == Path.GetFileName(text) &&
            summary.Bytes == (ulong)new FileInfo(text).Length && summary.Digests.Count == expected.Count &&
            summary.Digests.Count == (method == "*" ? 10 : 1) &&
            summary.Digests.All(d => expected.GetValueOrDefault((d.Method, "data")) == d.Data));
    }
    using (var job = new ArchiveJob(_ => new()))
    {
        var (summary, outcome) = FileSystemOperations.CalculateHashes(input, [child, text], "*", job);
        var expected = Cli("*", child, text);
        Check("recursive selection matches 7-Zip data and relative-name aggregates for all algorithms",
            outcome.Succeeded && summary is { Files: 2, Folders: 1 } && summary.Digests.Count == 10 &&
            summary.Digests.All(d => expected.GetValueOrDefault((d.Method, "data")) == d.Data &&
                expected.GetValueOrDefault((d.Method, "data and names")) == d.DataAndNames));
    }
    using (var job = new ArchiveJob(_ => new()))
    using (File.Open(text, FileMode.Open, FileAccess.Read, FileShare.None))
    {
        var (summary, outcome) = FileSystemOperations.CalculateHashes(input, [child, text], "CRC32", job);
        Check("sharing violation names the file and exposes no partial checksum",
            !outcome.Succeeded && summary == null && outcome.Issues.Any(e => e.Code == 32 && e.Path1 == text));
    }
    string large = Path.Combine(input, "cancel-hash.bin");
    using (var stream = File.Create(large)) stream.SetLength(9 * 1024 * 1024);
    ArchiveJob? cancel = null;
    using (cancel = new ArchiveJob(e =>
    {
        if (e.Kind == ArchiveEventKind.Progress && e.Completed > 0) cancel!.Cancel();
        return new();
    }))
    {
        var (summary, outcome) = FileSystemOperations.CalculateHashes(input, [large], "*", cancel);
        Check("hash cancellation during a read publishes no digest", outcome.Cancelled && summary == null);
    }
}
