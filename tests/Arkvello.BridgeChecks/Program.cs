using System.Diagnostics;
using System.Text.Json;
using System.Formats.Tar;
using Arkvello.Services;

string repo = Path.GetFullPath(args.Length > 0 ? args[0] : ".");
string root = Path.Combine(repo, "build", "bridge-checks-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
string input = Path.Combine(root, "input"); Directory.CreateDirectory(input);
File.WriteAllText(Path.Combine(input, "точный [1].txt"), "Содержимое Ω");
File.WriteAllText(Path.Combine(input, "another.txt"), "Another file");
Directory.CreateDirectory(Path.Combine(input, "папка"));
File.WriteAllText(Path.Combine(input, "папка", "inner.txt"), "nested folder");
// Enough actual data for progress/cancel; no sleeps or manufactured metrics.
using (var file = File.Create(Path.Combine(input, "large.bin")))
{
    byte[] bytes = new byte[1024 * 1024]; new Random(17).NextBytes(bytes);
    for (int i = 0; i < 96; ++i) file.Write(bytes);
}
var checks = new List<object>();
void Check(string name, bool ok) { checks.Add(new { name, passed = ok }); Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}"); if (!ok) throw new Exception(name); }
void Make(string name, params string[] options)
{
    var start = new ProcessStartInfo(Path.Combine(repo, "build", "windows-x64", "7z.exe")) { WorkingDirectory = input, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (string arg in new[] { "a", Path.Combine(root, name), ".", "-mx=0" }.Concat(options)) start.ArgumentList.Add(arg);
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
    process.WaitForExit(); Task.WaitAll(output, error);
    if (process.ExitCode != 0) throw new Exception("Fixture creation failed: " + error.Result);
}
NativeArchive Open(string name, string? password = null)
{
    using var job = new ArchiveJob(e => e.Kind == ArchiveEventKind.Password ? new(0, password) : new());
    var opened = NativeArchive.Open(Path.Combine(root, name), job);
    Check("open " + name, opened.Result.Succeeded && opened.Archive != null);
    return opened.Archive!;
}
int Original7Zip(params string[] arguments)
{
    var start = new ProcessStartInfo(Path.Combine(repo, "build", "windows-x64", "7z.exe"))
    {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
    };
    foreach (string argument in arguments) start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEndAsync();
    var errors = process.StandardError.ReadToEndAsync();
    process.WaitForExit();
    Task.WaitAll(output, errors);
    if (process.ExitCode != 0) Console.WriteLine(output.Result + errors.Result);
    return process.ExitCode;
}
void CheckArchiveWriting()
{
    var formats = ArchiveWriting.Formats();
    Check("read writable formats from adjacent codec", new[] { "7z", "zip", "tar", "gzip", "xz" }
        .All(name => formats.Any(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase))));
    Check("ZIP reports Windows, Unix and DOS timestamp precision",
        formats.Single(f => f.Name.Equals("zip", StringComparison.OrdinalIgnoreCase)) is
            { TimePrecisions: 7, DefaultTimePrecision: 0 });
    var lzma = ArchiveWriting.EstimateMemory("7z", "LZMA2", 5, 2, 32UL << 20);
    var parallelLzma = ArchiveWriting.EstimateMemory("7z", "LZMA2", 5, 4, 32UL << 20);
    Check("LZMA2 estimate includes dictionary, parallel block buffering and decoder",
        lzma is { } l && parallelLzma is { } p && l.Compression > l.Decompression &&
        p.Compression > l.Compression && p.Decompression == 34UL << 20);
    var solidXz = ArchiveWriting.EstimateMemory("xz", "LZMA2", 5, 4, 32UL << 20, 1, limit: 16UL << 20);
    Check("solid XZ estimates one block and reports the requested budget",
        solidXz is { } x && x.Compression == lzma!.Value.Compression && x.Budget == 16UL << 20);
    Check("store estimate is one MiB in both directions",
        ArchiveWriting.EstimateMemory("zip", "Deflate", 0, 4) is { Compression: 1UL << 20, Decompression: 1UL << 20 });
    string output = Path.Combine(root, "write"); Directory.CreateDirectory(output);
    string member = Path.Combine(input, "точный [1].txt");
    string folder = Path.Combine(input, "папка");
    var properties = new Dictionary<string, string> { ["x"] = "5" };
    var request = new ArchiveWriteRequest(Path.Combine(output, "данные.7z"), "7z", [member, folder], properties, []);
    using (var job = new ArchiveJob(_ => new()))
    {
        var result = ArchiveWriting.Run(request, job);
        Check($"create 7z through service (0x{result.HResult:X8}, {string.Join(" / ", result.Issues.Select(e => e.Path1))})", result.Succeeded);
    }
    string extracted = Path.Combine(output, "extracted");
    Check("original 7-Zip extracts exact Unicode files and folder hierarchy",
        Original7Zip("x", "-y", "-o" + extracted, request.Destination) == 0 &&
        File.ReadAllBytes(Path.Combine(extracted, Path.GetFileName(member))).SequenceEqual(File.ReadAllBytes(member)) &&
        File.ReadAllBytes(Path.Combine(extracted, "папка", "inner.txt")).SequenceEqual(File.ReadAllBytes(Path.Combine(folder, "inner.txt"))));
    using (var job = new ArchiveJob(_ => new()))
    using (var archive = NativeArchive.Open(request.Destination, job).Archive!)
    {
        var entries = archive.ReadEntries();
        uint inner = entries.Single(e => e.Path.EndsWith("inner.txt")).Index;
        uint top = entries.Single(e => e.Path == Path.GetFileName(member)).Index;
        var catalog = new TemporaryCopies(Path.Combine(output, "clipboard-catalog"));
        var clipboard = new ArchiveTemporaryFile("clipboard", Path.Combine(output, "clipboard-files"));
        var clipboardTree = ArchiveClipboard.Describe(entries, "", job);
        using (catalog.TrackClipboard(clipboard.DirectoryPath, clipboardTree, "test archive", request.Destination))
        {
            var staged = archive.ExtractInteractive(entries.Select(e => e.Index).ToArray(), clipboard.DirectoryPath, job,
                test: false, new(Streams: false, RegularFilesOnly: true));
            Check("clipboard staging retains Unicode names and provides only top-level files and folders",
                staged.Succeeded && ArchiveClipboard.RootItems(clipboard.DirectoryPath, clipboardTree)
                    .Select(Path.GetFileName).Order(StringComparer.Ordinal)
                    .SequenceEqual(new[] { Path.GetFileName(member), "папка" }.Order(StringComparer.Ordinal)));
            ArchiveClipboard.Verify(clipboard.DirectoryPath, clipboardTree, job);
        }
        var savedCopy = catalog.Read(job).Single();
        string unrelated = Path.Combine(clipboard.DirectoryPath, "outside.txt");
        File.WriteAllText(unrelated, "outside the tracked selection");
        bool cleanupRefused = false;
        try { catalog.Delete(savedCopy); }
        catch (IOException) { cleanupRefused = true; }
        Check("clipboard cleanup protects the original tree when the staging folder contains an extra file",
            cleanupRefused && File.Exists(unrelated) && File.Exists(Path.Combine(clipboard.DirectoryPath, Path.GetFileName(member))));
        File.Delete(unrelated);
        catalog.Delete(savedCopy);
        Check("clipboard cleanup deletes only the recorded batch", !Directory.Exists(clipboard.DirectoryPath) &&
            catalog.Read(job).Length == 0 && File.Exists(request.Destination));
        var nestedItems = ArchiveClipboard.Describe(entries.Where(e => e.Index == inner), "папка/", job);
        string fromSubfolder = Path.Combine(output, "clipboard-subfolder");
        Check("clipboard extraction in a subfolder drops only the current prefix",
            archive.ExtractInteractive([inner], fromSubfolder, job, test: false,
                new(ArchiveExtractPath.Current, Streams: false, RelativePrefix: "папка", RegularFilesOnly: true)).Succeeded &&
            nestedItems.Single().RelativePath == "inner.txt" &&
            File.ReadAllText(ArchiveClipboard.RootItems(fromSubfolder, nestedItems).Single()) == "nested folder");
        var single = archive.CalculateHashes([top], "SHA256", job);
        Check($"archive-member stream SHA256 matches the exact Unicode source (0x{single.Result.HResult:X8})",
            single.Result.Succeeded && single.Summary is { Files: 1, Folders: 0 } hash &&
            hash.FirstFile == Path.GetFileName(member) &&
            hash.Digests.Single().Data.Equals(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(member))),
                StringComparison.OrdinalIgnoreCase));
        var all = archive.CalculateHashes(entries.Select(item => item.Index).ToArray(), "*", job);
        using var diskJob = new ArchiveJob(_ => new());
        int disk = NativeApi.av_hash(diskJob, input, [Path.GetFileName(member), Path.GetFileName(folder)], 2, "*");
        var diskSummary = diskJob.ReadHashSummary();
        Check("archive and source tree use the same ten 7-Zip data and name digests",
            disk == 0 && all.Result.Succeeded && all.Summary is { Files: 2, Folders: 1 } tree &&
            tree.Bytes == diskSummary.Bytes && tree.Digests.Count == 10 && tree.Digests.SequenceEqual(diskSummary.Digests));
        string flat = Path.Combine(output, "flat"); Directory.CreateDirectory(flat);
        File.WriteAllText(Path.Combine(flat, "inner.txt"), "existing");
        Check("flat extraction and rename-existing policy", archive.Extract([inner], flat, job,
            settings: new(ArchiveExtractPath.Flat, ArchiveOverwrite.RenameExisting)).Succeeded &&
            File.ReadAllText(Path.Combine(flat, "inner.txt")) == "nested folder" &&
            Directory.GetFiles(flat, "inner*").Any(p => File.ReadAllText(p) == "existing"));
        string relative = Path.Combine(output, "relative");
        Check("extract relative to open archive folder", archive.Extract([inner], relative, job,
            settings: new(ArchiveExtractPath.Current, RelativePrefix: "папка")).Succeeded &&
            File.ReadAllText(Path.Combine(relative, "inner.txt")) == "nested folder");
        string selective = Path.Combine(output, "selected-deletion.7z");
        Check("delete exact native index through Agent", archive.CanDeleteItems && archive.DeleteItems([top], selective, job).Succeeded);
        using var retained = NativeArchive.Open(selective, job).Archive!;
        Check("deletion preserves folder and remaining member", retained.ReadEntries().Count == 2 &&
            retained.ReadEntries().Any(e => e.Path.EndsWith("inner.txt")) &&
            !retained.ReadEntries().Any(e => e.Path == Path.GetFileName(member)));
        string empty = Path.Combine(output, "empty-deletion.7z");
        Check("delete all entries writes a readable empty archive", archive.DeleteItems(entries.Select(e => e.Index).ToArray(), empty, job).Succeeded);
        using var emptyArchive = NativeArchive.Open(empty, job).Archive!;
        Check("empty archive can be opened", emptyArchive.ReadEntries().Count == 0);
    }
    string customWork = Path.Combine(root, "рабочие архивы");
    bool scratchObserved = false;
    using (var job = new ArchiveJob(_ =>
    {
        scratchObserved |= Directory.Exists(customWork) && Directory.EnumerateDirectories(customWork).Any();
        return new();
    }))
        Check("update uses custom work folder and cleans up after publication", ArchiveWriting.Run(request with
        { UpdateExisting = true, Paths = [Path.Combine(input, "another.txt")] }, job, customWork).Succeeded &&
            scratchObserved && !Directory.EnumerateFileSystemEntries(customWork).Any());
    using (var job = new ArchiveJob(_ => new()))
    using (var archive = NativeArchive.Open(request.Destination, job).Archive!)
        Check("updated archive contains both old and new members", archive.ReadEntries().Any(e => e.Path == "another.txt") &&
            archive.ReadEntries().Any(e => e.Path == Path.GetFileName(member)));
    using (var job = new ArchiveJob(_ => new()))
        Check("create encrypted ZIP", ArchiveWriting.Run(request with
        {
            Destination = Path.Combine(output, "password.zip"), Format = "ZIP",
            Password = "Fixture-Stage5", Properties = new Dictionary<string, string> { ["x"] = "5", ["em"] = "AES256" }
        }, job).Succeeded);
    Check("original 7-Zip tests encrypted ZIP", Original7Zip("t", "-pFixture-Stage5", Path.Combine(output, "password.zip")) == 0);
    using (var job = new ArchiveJob(_ => new()))
        Check("create 7z with encrypted data and public filenames", ArchiveWriting.Run(request with
        {
            Destination = Path.Combine(output, "encrypted-data.7z"), Password = "Fixture-Stage5"
        }, job).Succeeded);
    foreach (string name in new[] { "password.zip", "encrypted-data.7z" })
    {
        using var encrypted = Open(Path.Combine(output, name));
        uint[] indices = encrypted.ReadEntries().Select(e => e.Index).ToArray();
        foreach (bool test in new[] { false, true })
        {
            int attempts = 0;
            bool retry = false, clean = false;
            string destination = Path.Combine(output, name + (test ? "-tested" : "-extracted"));
            using var job = new ArchiveJob(e =>
            {
                if (e.Kind != ArchiveEventKind.Password) return new();
                attempts++;
                if (attempts == 2)
                {
                    retry = (e.Flags & ArchiveJob.RetryPassword) != 0;
                    clean = !Directory.Exists(destination);
                }
                return new(0, attempts == 1 ? "wrong" : "Fixture-Stage5");
            });
            var result = encrypted.ExtractInteractive(indices, destination, job, test, new());
            Check($"{name} retries {(test ? "testing" : "extracting")} member data before writing and reuses corrected password",
                result.Succeeded && attempts == 2 && retry && clean && (test
                    ? !Directory.Exists(destination)
                    : File.ReadAllBytes(Path.Combine(destination, Path.GetFileName(member))).SequenceEqual(File.ReadAllBytes(member))));
        }
        using var cancelled = new ArchiveJob(e => e.Kind == ArchiveEventKind.Password
            ? (e.Flags & ArchiveJob.RetryPassword) == 0 ? new(0, "wrong") : new(-1)
            : new());
        string abandoned = Path.Combine(output, name + "-abandoned");
        Check($"{name} cancelled password retry leaves destination untouched",
            encrypted.ExtractInteractive(indices, abandoned, cancelled, false, new()).Cancelled && !Directory.Exists(abandoned));
        int hashPasswords = 0;
        using var hashJob = new ArchiveJob(e => e.Kind == ArchiveEventKind.Password
            ? new(0, ++hashPasswords == 1 ? "wrong" : "Fixture-Stage5") : new());
        var hashed = encrypted.CalculateHashes(indices, "CRC32", hashJob);
        Check($"{name} retries encrypted member hashing and publishes one complete digest",
            hashed.Result.Succeeded && hashed.Summary?.Digests.Count == 1 && hashPasswords == 2);
        string clipboardFolder = Path.Combine(output, name + "-clipboard");
        int clipboardPasswords = 0;
        using var clipboardJob = new ArchiveJob(e => e.Kind == ArchiveEventKind.Password
            ? new(0, ++clipboardPasswords == 1 ? "wrong" : "Fixture-Stage5") : new());
        var staging = encrypted.ExtractInteractive(indices, clipboardFolder, clipboardJob, test: false,
            new(Streams: false, RegularFilesOnly: true));
        Check($"{name} stages clipboard files after retrying the password",
            staging.Succeeded && clipboardPasswords == 2 &&
            File.ReadAllBytes(Path.Combine(clipboardFolder, Path.GetFileName(member))).SequenceEqual(File.ReadAllBytes(member)));
    }
    using (var job = new ArchiveJob(_ => new()))
        Check("create encrypted headers in 7z", ArchiveWriting.Run(request with
        {
            Destination = Path.Combine(output, "headers.7z"), Password = "Fixture-Stage5",
            Properties = new Dictionary<string, string> { ["x"] = "5", ["he"] = "on" }
        }, job).Succeeded);
    Check("original 7-Zip tests encrypted headers", Original7Zip("t", "-pFixture-Stage5", Path.Combine(output, "headers.7z")) == 0);
    int passwordRequests = 0;
    bool retriedPassword = false;
    using (var job = new ArchiveJob(e =>
    {
        if (e.Kind != ArchiveEventKind.Password) return new();
        passwordRequests++;
        retriedPassword |= (e.Flags & ArchiveJob.RetryPassword) != 0;
        return new(0, passwordRequests == 1 ? "wrong" : "Fixture-Stage5");
    }))
    {
        var opened = job.OpenWithPasswordRetry(() => NativeArchive.Open(Path.Combine(output, "headers.7z"), job));
        using var encrypted = opened.Value;
        Check("retry encrypted headers with a corrected password", encrypted != null && opened.Result.Succeeded && retriedPassword && passwordRequests == 2);
    }
    string sfx = Path.Combine(output, "self-extract.exe");
    using (var job = new ArchiveJob(_ => new()))
        Check("create self-extracting 7z", ArchiveWriting.Run(request with
        { Destination = sfx, SfxModule = Path.Combine(repo, "build", "windows-x64", "7z.sfx") }, job).Succeeded);
    Check("original 7-Zip opens SFX archive", File.ReadAllBytes(sfx).AsSpan(0, 2).SequenceEqual("MZ"u8) &&
        Original7Zip("t", sfx) == 0);
    using (var job = new ArchiveJob(_ => new()))
    using (var session = ArchiveSession.Open(sfx, job).Session!)
    {
        uint index = session.Entries.Single(e => e.Path == Path.GetFileName(member)).Index;
        var deleted = session.StageDeletion([index], job, output);
        using var result = deleted.File;
        byte[] stub = File.ReadAllBytes(Path.Combine(repo, "build", "windows-x64", "7z.sfx"));
        Check("SFX deletion preserves the complete executable stub and remaining data",
            deleted.Result.Succeeded && result != null && File.ReadAllBytes(result.Path).AsSpan().StartsWith(stub) &&
            Original7Zip("t", result.Path) == 0);
    }
    string split = Path.Combine(output, "parts.7z");
    using (var job = new ArchiveJob(_ => new()))
        Check("create several 7z volumes", ArchiveWriting.Run(request with
        { Destination = split, Properties = new Dictionary<string, string> { ["x"] = "0" }, Volumes = [40, 60] }, job).Succeeded);
    Check("original 7-Zip tests split archive", new FileInfo(split + ".001").Length == 40 &&
        new FileInfo(split + ".002").Length == 60 && Original7Zip("t", split + ".001") == 0);
    string disposable = Path.Combine(input, "remove-after-archive.txt");
    File.WriteAllText(disposable, "preserve this in the archive");
    string published = Path.Combine(output, "source-removal.7z");
    var removal = request with
    {
        Destination = published, Paths = [disposable], Volumes = [40], Flags = ArchiveWriteFlags.DeleteSources
    };
    File.WriteAllText(published + ".002", "existing volume");
    using (var job = new ArchiveJob(_ => new()))
    {
        bool conflict = false;
        try { ArchiveWriting.Run(removal, job); }
        catch (IOException) { conflict = true; }
        Check("volume publication conflict keeps sources and existing volume intact",
            conflict && File.Exists(disposable) && !File.Exists(published + ".001") && File.ReadAllText(published + ".002") == "existing volume");
    }
    File.Delete(published + ".002");
    using (var job = new ArchiveJob(_ => new()))
        Check("source removal runs after publishing all volumes",
            ArchiveWriting.Run(removal, job).Succeeded && !File.Exists(disposable) && Original7Zip("t", published + ".001") == 0);
    string disposableFolder = Directory.CreateDirectory(Path.Combine(input, "folder-after-archive")).FullName;
    string subfolder = Directory.CreateDirectory(Path.Combine(disposableFolder, "папка")).FullName;
    File.WriteAllText(Path.Combine(subfolder, "contents.txt"), "verified after removing folder");
    string folderArchive = Path.Combine(output, "folder-source-removal.7z");
    using (var job = new ArchiveJob(_ => new()))
    {
        var result = ArchiveWriting.Run(removal with { Destination = folderArchive, Paths = [disposableFolder], Volumes = [] }, job);
        string folderOutput = Path.Combine(output, "folder-output");
        Check($"folder removal archives and retains bytes before removing the selected tree ({string.Join(" / ", result.Issues.Select(e => e.Path1))})",
            result.Succeeded && !Directory.Exists(disposableFolder) && Original7Zip("x", "-y", "-o" + folderOutput, folderArchive) == 0 &&
            File.ReadAllText(Path.Combine(folderOutput, "folder-after-archive", "папка", "contents.txt")) == "verified after removing folder");
    }
    string guardedUpdate = Directory.CreateDirectory(Path.Combine(output, "guarded-update")).FullName;
    string updatedArchive = Path.Combine(guardedUpdate, "existing.7z");
    File.Copy(request.Destination, updatedArchive);
    string inputForUpdate = Path.Combine(input, "move-into-existing.txt");
    File.WriteAllText(inputForUpdate, "archive publication precedes source removal");
    var moveIntoArchive = removal with { Destination = updatedArchive, Paths = [inputForUpdate], Volumes = [], UpdateExisting = true };
    using (var job = new ArchiveJob(_ => new()))
    using (var blocker = new FileStream(updatedArchive, FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        bool conflict = false;
        try { ArchiveWriting.Run(moveIntoArchive, job); }
        catch (IOException) { conflict = true; }
        Check("blocked archive replacement preserves the original and the selected source",
            conflict && File.Exists(inputForUpdate) && File.ReadAllBytes(updatedArchive).SequenceEqual(File.ReadAllBytes(request.Destination)));
    }
    using (var job = new ArchiveJob(_ => new()))
    {
        var result = ArchiveWriting.Run(moveIntoArchive, job);
        string updateOutput = Path.Combine(output, "move-into-existing");
        Check($"archive update removes the source after publishing its archived bytes (0x{result.HResult:X8})",
            result.Succeeded && !File.Exists(inputForUpdate) && Original7Zip("x", "-y", "-o" + updateOutput, updatedArchive) == 0 &&
            File.ReadAllText(Path.Combine(updateOutput, "move-into-existing.txt")) == "archive publication precedes source removal" &&
            File.Exists(Path.Combine(updateOutput, Path.GetFileName(member))));
    }
    byte[] before = File.ReadAllBytes(request.Destination);
    bool cancelledDuringWriting = false, addingLargeFile = false;
    using (var job = new ArchiveJob(e =>
    {
        if (e.Kind == ArchiveEventKind.CurrentPath && e.Path1.EndsWith("large.bin")) addingLargeFile = true;
        if (!addingLargeFile || e.Kind != ArchiveEventKind.Progress || e.Completed == 0) return new();
        cancelledDuringWriting = true;
        return new(-1);
    }))
        Check("cancel update while writing retains original archive", ArchiveWriting.Run(request with
        {
            UpdateExisting = true, Paths = [Path.Combine(input, "large.bin")],
            Properties = new Dictionary<string, string> { ["x"] = "0" }
        }, job).Cancelled && cancelledDuringWriting && File.ReadAllBytes(request.Destination).SequenceEqual(before));
    using (var job = new ArchiveJob(_ => new()))
        Check("missing input reports an issue without publishing", !ArchiveWriting.Run(request with
        {
            Destination = Path.Combine(output, "missing.7z"), Paths = [Path.Combine(input, "missing.txt")]
        }, job).Succeeded && !File.Exists(Path.Combine(output, "missing.7z")));
    Check("completed and failed operations remove owned staging folders", !Directory.EnumerateDirectories(output, ".arkvello-*").Any());
    foreach (var (format, extension, paths, options) in new[]
    {
        ("tar", ".tar", new[] { member, folder }, new Dictionary<string, string> { ["m"] = "POSIX", ["tp"] = "3", ["ta"] = "on" }),
        ("zip", ".zip", new[] { member, folder }, new Dictionary<string, string> { ["m"] = "BZip2", ["d"] = "900000b", ["tp"] = "2" }),
        ("bzip2", ".bz2", new[] { member }, new Dictionary<string, string> { ["x"] = "5", ["mt"] = "2", ["d"] = "300000b" }),
        ("gzip", ".gz", new[] { member }, new Dictionary<string, string> { ["x"] = "5", ["m"] = "Deflate" }),
        ("xz", ".xz", new[] { member }, new Dictionary<string, string> { ["x"] = "3", ["mt"] = "1", ["d"] = "1m", ["s"] = "1m" })
    })
    {
        string name = Path.Combine(output, "format" + extension);
        using var job = new ArchiveJob(_ => new());
        var result = ArchiveWriting.Run(request with { Destination = name, Format = format, Paths = paths, Properties = options }, job);
        Check($"create and test {format} (0x{result.HResult:X8})", result.Succeeded && Original7Zip("t", name) == 0);
    }

    string zipMetadata = Path.Combine(output, "ntfs-times.zip");
    DateTime created = new(2023, 6, 15, 12, 34, 56, DateTimeKind.Utc);
    File.SetCreationTimeUtc(member, created);
    using (var job = new ArchiveJob(_ => new()))
        Check("ZIP stores explicit NTFS creation time", ArchiveWriting.Run(request with
        {
            Destination = zipMetadata, Format = "zip", Paths = [member],
            Properties = new Dictionary<string, string> { ["tp"] = "0", ["tc"] = "on" }
        }, job).Succeeded);
    string restored = Path.Combine(output, "ntfs-times");
    Check("original 7-Zip restores exact ZIP creation time",
        Original7Zip("x", "-y", "-o" + restored, zipMetadata) == 0 &&
        File.GetCreationTimeUtc(Path.Combine(restored, Path.GetFileName(member))) == created);

    string seed = Directory.CreateDirectory(Path.Combine(input, "baseline", "items")).FullName;
    string newer = Directory.CreateDirectory(Path.Combine(input, "update", "items")).FullName;
    File.WriteAllText(Path.Combine(seed, "existing.txt"), "original");
    File.WriteAllText(Path.Combine(seed, "absent.txt"), "kept according to action");
    File.WriteAllText(Path.Combine(newer, "existing.txt"), "new content");
    File.WriteAllText(Path.Combine(newer, "added.txt"), "new file");
    File.SetLastWriteTimeUtc(Path.Combine(seed, "existing.txt"), created);
    File.SetLastWriteTimeUtc(Path.Combine(newer, "existing.txt"), created.AddDays(1));
    foreach (var mode in Enum.GetValues<ArchiveUpdateAction>())
    {
        using var originalJob = new ArchiveJob(_ => new());
        using var updateJob = new ArchiveJob(_ => new());
        var fixture = request with { Destination = Path.Combine(output, $"{mode}.7z"), Paths = [seed] };
        string actual = Path.Combine(output, mode.ToString());
        bool completed = ArchiveWriting.Run(fixture, originalJob).Succeeded &&
            ArchiveWriting.Run(fixture with { Paths = [newer], Action = mode, UpdateExisting = true }, updateJob).Succeeded;
        Check($"{mode} preserves the original update action semantics",
            completed && Original7Zip("x", "-y", "-o" + actual, fixture.Destination) == 0 &&
            File.ReadAllText(Path.Combine(actual, "items", "existing.txt")) == "new content" &&
            File.Exists(Path.Combine(actual, "items", "absent.txt")) == (mode != ArchiveUpdateAction.Synchronize) &&
            File.Exists(Path.Combine(actual, "items", "added.txt")) == (mode != ArchiveUpdateAction.Freshen));
    }
}
try
{
    Check("adjacent native payload loads", NativeDependencies.Check(AppContext.BaseDirectory) == null);
    Check("missing native DLL has an actionable message", NativeDependencies.Check(root)?.Contains("Arkvello.Native.dll", StringComparison.Ordinal) == true);
    string badPayload = Path.Combine(root, "bad-payload"); Directory.CreateDirectory(badPayload);
    File.WriteAllText(Path.Combine(badPayload, "Arkvello.Native.dll"), "not a Windows DLL");
    Check("invalid native DLL has an actionable message", NativeDependencies.Check(badPayload)?.Contains("Windows x64", StringComparison.Ordinal) == true);
    CheckArchiveWriting();
    CheckTemporaryCopies();
    CheckChecksumFiles();
    CheckBenchmark();
    Make("sample.7z"); Make("encrypted.7z", "-pStage3FixtureOnly", "-mhe=on");
    using (var pausedHash = new ManualResetEventSlim())
    using (var hashJob = new ArchiveJob(e => { if (e.Kind == ArchiveEventKind.Paused) pausedHash.Set(); return new(); }))
    {
        hashJob.Pause(true);
        var hashing = Task.Run(() => ArchiveSourceStamp.Capture(Path.Combine(root, "sample.7z"), hashJob));
        try
        {
            Check("managed source hashing cooperatively pauses", pausedHash.Wait(TimeSpan.FromSeconds(5)) && !hashing.IsCompleted);
            hashJob.Cancel();
            try { hashing.GetAwaiter().GetResult(); Check("cancel wakes paused managed hashing", false); }
            catch (OperationCanceledException) { Check("cancel wakes paused managed hashing", true); }
        }
        finally { hashJob.Cancel(); try { hashing.GetAwaiter().GetResult(); } catch (OperationCanceledException) { } }
    }
    // The upstream # parser deliberately declines a single intact archive.
    var fragment = Path.Combine(root, "fragment.7z");
    Check("create parser input", Original7Zip("a", fragment, Path.Combine(input, "another.txt")) == 0);
    var segment = File.ReadAllBytes(fragment);
    string composite = Path.Combine(root, "two-archives.bin");
    File.WriteAllBytes(composite, [.. segment, .. segment]);
    Check("original parser accepts concatenated archives", Original7Zip("l", "-t#", composite) == 0);
    foreach (var mode in new[] { ArchiveOpenMode.Single, ArchiveOpenMode.Parser })
    {
        using var modeJob = new ArchiveJob(_ => new());
        var opened = ArchiveSession.Open(mode == ArchiveOpenMode.Single ? fragment : composite, modeJob, mode: mode);
        using var session = opened.Session;
        Check("Open Inside " + mode + " uses the native 7-Zip mode",
            opened.Result.Succeeded && session?.Mode == mode && session.Entries.Count == (mode == ArchiveOpenMode.Single ? 1 : 2));
    }
    using var arc = Open("sample.7z");
    var items = arc.ReadEntries();
    Check("typed Unicode item identity", items.Any(e => e.Path == "точный [1].txt" && e.Size > 0));
    var item = items.Single(e => e.Path == "точный [1].txt");
    Check("native schema exposes format property ids", arc.ReadColumns().Any(c => c.Id == 22));
    using (var propertyJob = new ArchiveJob(_ => new()))
    {
        var property = arc.ReadProperty(22, propertyJob);
        Check("dynamic method column uses native indices", property.Result.Succeeded && property.Values[item.Index].Text.Contains("Copy", StringComparison.OrdinalIgnoreCase));
        var metadata = arc.ReadDetails(propertyJob);
        Check("archive properties use the detected 7-Zip format", metadata.Result.Succeeded &&
            metadata.Values.Any(e => e.Column.Id == 20 && e.Value == "7z") && metadata.Values.Any(e => e.Column.Id == 44));
        var member = arc.ReadDetails(propertyJob, item.Index);
        Check("member properties include the Unicode path and CRC", member.Result.Succeeded &&
            member.Values.Any(e => e.Column.Id == 3 && e.Value == item.Path) &&
            member.Values.Any(e => e.Column.Id == 19 && e.Value.Length == 8) &&
            member.Values.All(e => e.Column.Id != 44));
        var invalid = arc.ReadDetails(propertyJob, uint.MaxValue);
        Check("out-of-range member properties return no values", !invalid.Result.Succeeded && invalid.Values.Count == 0);
    }
    using (var propertyJob = new ArchiveJob(_ => new()))
    {
        var sizes = arc.ReadProperty(7, propertyJob);
        Check("native numeric properties keep numeric sort keys", sizes.Result.Succeeded && Equals(sizes.Values[item.Index].SortKey, (decimal)item.Size!.Value));
    }
    using (var propertyJob = new ArchiveJob(_ => new()))
    {
        propertyJob.Cancel();
        var property = arc.ReadProperty(22, propertyJob);
        Check("dynamic property loading cancels without partial presentation", property.Result.Cancelled && property.Values.Count == 0);
        var details = arc.ReadDetails(propertyJob, item.Index);
        Check("property dialog data honors cancellation", details.Result.Cancelled && details.Values.Count == 0);
    }
    string dest = Path.Combine(root, "output");
    using (var job = new ArchiveJob(_ => new())) Check("extract explicit index", arc.Extract([item.Index], dest, job).Succeeded);
    Check("exact Unicode content and no unselected files", File.ReadAllText(Path.Combine(dest, item.Path)) == "Содержимое Ω" && Directory.GetFiles(dest).Length == 1);
    for (int answer = 0; answer <= 5; ++answer)
    {
        string dir = Path.Combine(root, "conflict-" + answer); Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, item.Path), "existing");
        bool asked = false;
        using var job = new ArchiveJob(e => { if (e.Kind == ArchiveEventKind.Overwrite) { asked = true; Check("conflict sizes " + answer, (e.Flags & 3) == 3 && e.Size1 == 8); return new(answer); } return new(); });
        var result = arc.Extract([item.Index], dir, job);
        Check("overwrite response " + answer, asked && (answer == 5 ? result.Cancelled : result.Succeeded));
        Check("overwrite content " + answer, answer is 0 or 1 ? File.ReadAllText(Path.Combine(dir, item.Path)) == "Содержимое Ω" : File.ReadAllText(Path.Combine(dir, item.Path)) == "existing");
        if (answer == 4) Check("auto rename incoming", Directory.GetFiles(dir).Length == 2);
    }
    using (var job = new ArchiveJob(e => e.Kind == ArchiveEventKind.Password ? new(0, "wrong") : new()))
    {
        var opened = NativeArchive.Open(Path.Combine(root, "encrypted.7z"), job);
        Check("wrong header password is failure", opened.Result.HResult != 0 && opened.Archive == null);
    }
    using (var encrypted = Open("encrypted.7z", "Stage3FixtureOnly"))
    using (var job = new ArchiveJob(e => e.Kind == ArchiveEventKind.Password ? new(0, "Stage3FixtureOnly") : new()))
        Check("password retry then extract", encrypted.Extract([encrypted.ReadEntries().Single(e => e.Path == item.Path).Index], Path.Combine(root, "encrypted-out"), job).Succeeded);
    using (var job = new ArchiveJob(e => e.Kind == ArchiveEventKind.Password ? new(-1) : new()))
        Check("cancel password prompt", NativeArchive.Open(Path.Combine(root, "encrypted.7z"), job).Result.Cancelled);
    ArchiveJob? cancelJob = null; bool advanced = false;
    using (cancelJob = new ArchiveJob(e => { if (e.Kind == ArchiveEventKind.Progress && e.Completed > 0) { advanced = true; cancelJob!.Cancel(); } return new(); }))
        Check("cooperative cancel during actual work", arc.Extract([items.Single(e => e.Path == "large.bin").Index], Path.Combine(root, "cancel"), cancelJob).Cancelled && advanced);
    Check("cancel leaves partial output explicitly", File.Exists(Path.Combine(root, "cancel", "large.bin")) && new FileInfo(Path.Combine(root, "cancel", "large.bin")).Length < 96L * 1024 * 1024);
    ArchiveJob? pauseJob = null; bool requested = false, acknowledged = false;
    using (pauseJob = new ArchiveJob(e =>
    {
        if (e.Kind == ArchiveEventKind.Progress && e.Completed > 0 && !requested) { requested = true; pauseJob!.Pause(true); }
        if (e.Kind == ArchiveEventKind.Paused) { acknowledged = true; pauseJob!.Pause(false); }
        return new();
    })) Check("acknowledged cooperative pause/resume", arc.Extract([items.Single(e => e.Path == "large.bin").Index], Path.Combine(root, "pause"), pauseJob).Succeeded && acknowledged);
    var pausedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    ArchiveJob? blockedJob = null;
    using (blockedJob = new ArchiveJob(e =>
    {
        if (e.Kind == ArchiveEventKind.Progress && e.Completed > 0) blockedJob!.Pause(true);
        if (e.Kind == ArchiveEventKind.Paused) pausedSignal.TrySetResult();
        return new();
    }))
    {
        var worker = Task.Run(() => arc.Extract([items.Single(e => e.Path == "large.bin").Index], Path.Combine(root, "cancel-paused"), blockedJob));
        await pausedSignal.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(100);
        Check("paused native worker waits without completion", !worker.IsCompleted);
        blockedJob.Cancel();
        Check("cancel wakes paused worker and closes operation", (await worker.WaitAsync(TimeSpan.FromSeconds(10))).Cancelled);
    }
    using (var job = new ArchiveJob(_ => new())) Check("invalid item identity rejected", arc.Extract([uint.MaxValue], dest, job).HResult == unchecked((int)0x80070057));
    string exported = Path.Combine(root, "single-item.txt");
    using (var job = new ArchiveJob(_ => new())) Check("export exact native index to owned file", arc.ExportItem(item.Index, exported, job).Succeeded && File.ReadAllText(exported) == "Содержимое Ω");
    using (var job = new ArchiveJob(_ => new())) Check("export never overwrites existing output", !arc.ExportItem(item.Index, exported, job).Succeeded && File.ReadAllText(exported) == "Содержимое Ω");
    File.WriteAllText(exported, "Edited Ω with different length");
    string staged = Path.Combine(root, "staged.7z");
    byte[] originalHash = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(root, "sample.7z")));
    using (var job = new ArchiveJob(_ => new())) Check("Agent stages replacement by original index", arc.ReplaceItem(item.Index, exported, staged, job).Succeeded);
    Check("staging leaves original archive untouched", originalHash.SequenceEqual(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(root, "sample.7z")))));
    using (var updated = Open("staged.7z"))
    {
        var names = updated.ReadEntries();
        Check("Agent replacement retains original item names", names.Select(e => e.Path).SequenceEqual(items.Select(e => e.Path)));
        string output = Path.Combine(root, "updated-item.txt");
        using var job = new ArchiveJob(_ => new());
        Check("Agent replacement data round trip", updated.ExportItem(item.Index, output, job).Succeeded && File.ReadAllText(output) == "Edited Ω with different length");
    }
    using (var job = new ArchiveJob(e => e.Kind == ArchiveEventKind.Password ? new(-1) : new()))
    {
        var opened = NativeArchive.Open(staged, job);
        using var plain = opened.Archive;
        using var exportJob = new ArchiveJob(e => e.Kind == ArchiveEventKind.Password ? new(-1) : new());
        Check("plain replacement remains unencrypted", plain != null && plain.ExportItem(item.Index, Path.Combine(root, "plain-updated.txt"), exportJob).Succeeded);
    }
    ArchiveJob? cancelUpdate = null;
    bool updateAdvanced = false;
    using (cancelUpdate = new ArchiveJob(e => { if (e.Kind == ArchiveEventKind.Progress && e.Completed > 0) { updateAdvanced = true; cancelUpdate!.Cancel(); } return new(); }))
        Check("cancel update during actual archive writing", arc.ReplaceItem(item.Index, Path.Combine(input, "large.bin"), Path.Combine(root, "cancel-active-update.7z"), cancelUpdate).Cancelled && updateAdvanced);
    Check("cancel update leaves original readable", arc.ReadEntries().Count == items.Count && originalHash.SequenceEqual(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(root, "sample.7z")))));
    using (var job = new ArchiveJob(_ => new())) Check("update never overwrites existing output", !arc.ReplaceItem(item.Index, exported, staged, job).Succeeded);
    using (var job = new ArchiveJob(_ => new()))
    {
        job.Cancel();
        string output = Path.Combine(root, "cancel-update.7z");
        Check("cancel before update leaves source and no staged file", arc.ReplaceItem(item.Index, exported, output, job).Cancelled && !File.Exists(output));
    }
    // A path is not an identity: two entries have exactly the same name.
    using (var tar = new TarWriter(File.Create(Path.Combine(root, "duplicates.tar")), TarEntryFormat.Ustar))
        foreach (string text in new[] { "first duplicate", "second duplicate" })
        {
            using var bytes = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text));
            tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, "same.txt") { DataStream = bytes });
        }
    using (var duplicates = Open("duplicates.tar"))
    {
        Check("duplicate paths retain distinct indices", duplicates.ReadEntries().Count(e => e.Path == "same.txt") == 2);
        using (var job = new ArchiveJob(_ => new())) Check("replace second duplicate through Agent", duplicates.ReplaceItem(1, exported, Path.Combine(root, "duplicates-updated.tar"), job).Succeeded);
    }
    using (var memoryJob = new ArchiveJob(_ => new()))
    {
        byte[] virtualBytes = File.ReadAllBytes(Path.Combine(root, "duplicates.tar"));
        var openedMemory = NativeArchive.OpenMemory(virtualBytes, "virtual.tar", memoryJob);
        using var virtualArchive = openedMemory.Archive;
        Array.Clear(virtualBytes); GC.Collect(); GC.WaitForPendingFinalizers();
        Check("virtual input owns its bytes after managed buffer changes", openedMemory.Result.Succeeded && virtualArchive!.ReadEntries().Count == 2);
        string virtualOutput = Path.Combine(root, "virtual-second.txt");
        Check("virtual input exports exact duplicate native index", virtualArchive!.ExportItem(1, virtualOutput, memoryJob).Succeeded && File.ReadAllText(virtualOutput) == "second duplicate");
        Check("virtual update explicitly requires file-backed route", virtualArchive.ReplaceItem(1, exported, Path.Combine(root, "virtual-update.tar"), memoryJob).HResult == unchecked((int)0x80004001));
    }
    using (var memoryJob = new ArchiveJob(_ => new()))
    {
        memoryJob.Cancel();
        Check("virtual input cancels before copying bytes", NativeArchive.OpenMemory(File.ReadAllBytes(Path.Combine(root, "duplicates.tar")), "virtual.tar", memoryJob).Result.Cancelled);
    }
    using (var duplicates = Open("duplicates-updated.tar"))
    {
        using (var job = new ArchiveJob(_ => new())) Check("first duplicate unaffected", duplicates.ExportItem(0, Path.Combine(root, "dup-first.txt"), job).Succeeded && File.ReadAllText(Path.Combine(root, "dup-first.txt")) == "first duplicate");
        using (var job = new ArchiveJob(_ => new())) Check("second duplicate changed independently", duplicates.ExportItem(1, Path.Combine(root, "dup-second.txt"), job).Succeeded && File.ReadAllText(Path.Combine(root, "dup-second.txt")) == "Edited Ω with different length");
    }
    // Encrypted updates must not silently turn the changed entry into plaintext.
    using (var encrypted = Open("encrypted.7z", "Stage3FixtureOnly"))
    using (var job = new ArchiveJob(e => e.Kind == ArchiveEventKind.Password ? new(0, "Stage3FixtureOnly") : new()))
        Check("stage encrypted replacement", encrypted.ReplaceItem(item.Index, exported, Path.Combine(root, "encrypted-updated.7z"), job).Succeeded);
    using (var job = new ArchiveJob(e => e.Kind == ArchiveEventKind.Password ? new(-1) : new()))
    {
        var opened = NativeArchive.Open(Path.Combine(root, "encrypted-updated.7z"), job);
        using var encrypted = opened.Archive;
        Check("encrypted header remains protected after replacement", encrypted == null && opened.Result.Cancelled);
        bool protectedData = encrypted == null && opened.Result.Cancelled;
        if (encrypted != null)
        {
            using var exportJob = new ArchiveJob(e => e.Kind == ArchiveEventKind.Password ? new(-1) : new());
            protectedData = encrypted.ExportItem(encrypted.ReadEntries().Single(e => e.Path == item.Path).Index, Path.Combine(root, "without-password.txt"), exportJob).Cancelled;
        }
        Check("changed encrypted item still requires password", protectedData);
    }
    byte[] TarBytes(params (string Name, byte[] Data)[] files)
    {
        using var memory = new MemoryStream();
        using (var tar = new TarWriter(memory, TarEntryFormat.Ustar, leaveOpen: true))
            foreach (var file in files)
            {
                using var bytes = new MemoryStream(file.Data);
                tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, file.Name) { DataStream = bytes });
            }
        return memory.ToArray();
    }
    byte[] leaf = File.ReadAllBytes(Path.Combine(root, "duplicates.tar"));
    byte[] middle;
    using (var memory = new MemoryStream())
    {
        using (var zip = new System.IO.Compression.ZipArchive(memory, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            using var stream = zip.CreateEntry("папка/leaf.tar").Open(); stream.Write(leaf);
        }
        middle = memory.ToArray();
    }
    string nestedPath = Path.Combine(root, "nested.tar"), scratch = Path.Combine(root, "session-temp");
    byte[] nested = TarBytes(("middle.zip", middle), ("broken.7z", [1, 2, 3]), ("anchor.txt", [4, 5]));
    File.WriteAllBytes(nestedPath, nested);
    using (var job = new ArchiveJob(_ => new()))
    using (var session = ArchiveSession.Open(nestedPath, job).Session!)
    {
        Check("root workspace session opens", session != null && session.Entries.Count == 3);
        using (var cancel = new ArchiveJob(_ => new()))
        {
            cancel.Cancel();
            Check("cancel child open retains parent", session!.OpenChild(0, cancel, temporaryRoot: scratch).Result.Cancelled && session.Archive.ReadEntries().Count == 3);
        }
        using (var broken = new ArchiveJob(_ => new()))
            Check("bad child retains parent", session!.OpenChild(1, broken, temporaryRoot: scratch).Session == null && !session.IsClosed);
        using var middleJob = new ArchiveJob(_ => new());
        using var middleSession = session!.OpenChild(0, middleJob, temporaryRoot: scratch).Session!;
        using var leafJob = new ArchiveJob(_ => new());
        using var leafSession = middleSession.OpenChild(0, leafJob, "папка/", scratch).Session!;
        Check("three levels retain parent and index identity", leafSession.Parent == middleSession && middleSession.Parent == session && leafSession.ParentIndex == 0 && leafSession.ParentFolder == "папка/" && leafSession.Entries.Count == 2);
        using var updateJob = new ArchiveJob(_ => new());
        var stage = leafSession.StageReplacement(1, exported, updateJob, scratch);
        using var stagedRoot = stage.File;
        Check("stage nested edit through Agent chain", stage.Result.Succeeded && stagedRoot != null);
        Check("nested stage never mutates source", File.ReadAllBytes(nestedPath).SequenceEqual(nested));
        using var reopenJob = new ArchiveJob(_ => new());
        using var reopened = ArchiveSession.Open(stagedRoot!.Path, reopenJob).Session!;
        using var reopenMiddleJob = new ArchiveJob(_ => new());
        using var reopenedMiddle = reopened.OpenChild(0, reopenMiddleJob, temporaryRoot: scratch).Session!;
        using var reopenLeafJob = new ArchiveJob(_ => new());
        using var reopenedLeaf = reopenedMiddle.OpenChild(0, reopenLeafJob, temporaryRoot: scratch).Session!;
        using var verifyJob = new ArchiveJob(_ => new());
        string changed = Path.Combine(root, "nested-edited.txt");
        Check("nested edit survives reopening entire root chain", reopenedLeaf.Archive.ExportItem(1, changed, verifyJob).Succeeded && File.ReadAllText(changed) == "Edited Ω with different length");
        using var deletionJob = new ArchiveJob(_ => new());
        var deletion = leafSession.StageDeletion([1], deletionJob, scratch);
        using var deletionRoot = deletion.File;
        Check("stage nested deletion without changing source bytes", deletion.Result.Succeeded &&
            deletionRoot != null && File.ReadAllBytes(nestedPath).SequenceEqual(nested));
        using var verifyDeletion = new ArchiveJob(_ => new());
        using var deletedRoot = ArchiveSession.Open(deletionRoot!.Path, verifyDeletion).Session!;
        using var deletedMiddle = deletedRoot.OpenChild(0, verifyDeletion, temporaryRoot: scratch).Session!;
        using var deletedLeaf = deletedMiddle.OpenChild(0, verifyDeletion, "папка/", scratch).Session!;
        Check("nested deletion keeps remaining members and parent siblings",
            deletedLeaf.Entries.Select(e => e.Path).SequenceEqual(leafSession.Entries.Where(e => e.Index != 1).Select(e => e.Path)) &&
            deletedRoot.Entries.Select(e => e.Path).SequenceEqual(session.Entries.Select(e => e.Path)));
    }
    Check("closed nested sessions clean only owned temporary files", !Directory.EnumerateFiles(scratch, "*", SearchOption.AllDirectories).Any());
    // Full editor hand-off: original identity, nested staging, atomic replacement,
    // durable backup and conflicts. Every file below is a disposable fixture.
    string editTarget = Path.Combine(root, "edit-target.tar"); File.WriteAllBytes(editTarget, nested);
    using (var rootJob = new ArchiveJob(_ => new()))
    using (var editRoot = ArchiveSession.Open(editTarget, rootJob).Session!)
    using (var middleJob = new ArchiveJob(_ => new()))
    using (var editMiddle = editRoot.OpenChild(0, middleJob, temporaryRoot: scratch).Session!)
    using (var leafJob = new ArchiveJob(_ => new()))
    using (var editLeaf = editMiddle.OpenChild(0, leafJob, temporaryRoot: scratch).Session!)
    using (var editJob = new ArchiveJob(_ => new()))
    {
        Check("browsing does not hash the root archive", editRoot.RootSourceStamp == null && editLeaf.RootSourceStamp == null);
        try
        {
            using var writer = File.OpenWrite(editTarget);
            Check("live archive source denies competing writes", false);
        }
        catch (IOException error) when ((error.HResult & 0xFFFF) == 32) { Check("live archive source denies competing writes", true); }
        var handoff = ArchiveEdit.Begin(editLeaf, 1, editJob, scratch);
        Check("editing captures the retained root bytes", editRoot.RootSourceStamp == ArchiveSourceStamp.Capture(editTarget) &&
            editLeaf.RootSourceStamp == editRoot.RootSourceStamp);
        var edit = handoff.Edit!;
        Check("editor handoff exports exact duplicate index and journals recovery", handoff.Result.Succeeded && File.ReadAllText(edit.WorkingFile.Path) == "second duplicate" && File.Exists(Path.Combine(edit.RecoveryPath, "recovery.json")));
        Check("unmodified editor handoff detects no changes", !edit.HasChangesSinceExport());
        File.WriteAllText(edit.WorkingFile.Path, "editor nested result Ω");
        Check("editor detects content change", edit.HasChangesSinceExport());
        using (var locked = new FileStream(edit.WorkingFile.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            try { edit.Stage(editJob); Check("editor write lease rejects a half-written file", false); }
            catch (IOException) { Check("editor write lease rejects a half-written file", true); }
        }
        var prepared = edit.Stage(editJob);
        using var stagedEdit = prepared.File!;
        Check("editor stages validated nested root", prepared.Result.Succeeded && File.ReadAllBytes(editTarget).SequenceEqual(nested));
        try { edit.Commit(stagedEdit); Check("commit refuses live source session", false); }
        catch (InvalidOperationException) { Check("commit refuses live source session", true); }
        editLeaf.Dispose(); editMiddle.Dispose(); editRoot.Dispose();
        File.WriteAllText(edit.WorkingFile.Path, "editor saved again after staging");
        try { edit.Commit(stagedEdit); Check("commit detects an editor save after staging", false); }
        catch (IOException) { Check("commit detects an editor save after staging", File.ReadAllBytes(editTarget).SequenceEqual(nested) && File.ReadAllText(edit.WorkingFile.Path) == "editor saved again after staging"); }
        File.WriteAllText(edit.WorkingFile.Path, "editor nested result Ω");
        using (var blocked = new FileStream(editTarget, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try { edit.Commit(stagedEdit); Check("failed replacement preserves source and recovery", false); }
            catch (IOException) { Check("failed replacement preserves source and recovery", File.ReadAllBytes(editTarget).SequenceEqual(nested) && File.Exists(edit.WorkingFile.Path)); }
        }
        using (var cancelled = new ArchiveJob(_ => new()))
        {
            cancelled.Cancel();
            try { edit.Commit(stagedEdit, cancelled); Check("cancelled commit leaves original intact", false); }
            catch (OperationCanceledException) { Check("cancelled commit leaves original intact", File.ReadAllBytes(editTarget).SequenceEqual(nested)); }
        }
        // Same length, different contents: timestamp/size alone would miss this.
        byte[] competing = nested.ToArray(); competing[^1] ^= 1; File.WriteAllBytes(editTarget, competing);
        try { edit.Commit(stagedEdit); Check("commit detects competing same-length source", false); }
        catch (IOException) { Check("commit detects competing same-length source", File.ReadAllBytes(editTarget).SequenceEqual(competing) && File.Exists(edit.WorkingFile.Path)); }
        File.WriteAllBytes(editTarget, nested);
        string backup = edit.Commit(stagedEdit);
        Check("atomic commit retains exact original backup and recovery", File.ReadAllBytes(backup).SequenceEqual(nested) && File.Exists(Path.Combine(edit.RecoveryPath, "recovery.json")));
        using var verifyRootJob = new ArchiveJob(_ => new());
        using var verifiedRoot = ArchiveSession.Open(editTarget, verifyRootJob).Session!;
        using var verifyMiddleJob = new ArchiveJob(_ => new());
        using var verifiedMiddle = verifiedRoot.OpenChild(0, verifyMiddleJob, temporaryRoot: scratch).Session!;
        using var verifyLeafJob = new ArchiveJob(_ => new());
        using var verifiedLeaf = verifiedMiddle.OpenChild(0, verifyLeafJob, temporaryRoot: scratch).Session!;
        using var verifyBytesJob = new ArchiveJob(_ => new());
        string verifiedText = Path.Combine(root, "editor-verified.txt");
        Check("committed nested editor content survives full reopen", verifiedLeaf.Archive.ExportItem(1, verifiedText, verifyBytesJob).Succeeded && File.ReadAllText(verifiedText) == "editor nested result Ω");
    }
    // RAR5 is the upstream handler implementing interactive memory requests.
    // A valid stored item declares a 2 GiB dictionary; Copy does not allocate it.
    // This exercises the real format callback without a multi-GiB allocation.
    byte[] Var(ulong value)
    {
        var data = new List<byte>();
        do { byte part = (byte)(value & 127); value >>= 7; data.Add((byte)(part | (value != 0 ? 128 : 0))); } while (value != 0);
        return data.ToArray();
    }
    byte[] RarBlock(byte[] header)
    {
        byte[] content = Var((ulong)header.Length).Concat(header).ToArray();
        uint crc = uint.MaxValue;
        foreach (byte value in content) { crc ^= value; for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0); }
        return BitConverter.GetBytes(~crc).Concat(content).ToArray();
    }
    byte[] rarName = System.Text.Encoding.UTF8.GetBytes("memory.txt");
    byte[] rarData = System.Text.Encoding.UTF8.GetBytes("bounded memory callback fixture");
    byte[] rarHeader = new byte[] { 2, 2 }.Concat(Var((ulong)rarData.Length)).Concat(new byte[] { 0 }).Concat(Var((ulong)rarData.Length)).Concat(new byte[] { 0 }).Concat(Var(14UL << 10)).Concat(new byte[] { 0 }).Concat(Var((ulong)rarName.Length)).Concat(rarName).ToArray();
    File.WriteAllBytes(Path.Combine(root, "memory.rar"), new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1a, 0x07, 0x01, 0 }.Concat(RarBlock([1, 0, 0])).Concat(RarBlock(rarHeader)).Concat(rarData).Concat(RarBlock([5, 0, 0])).ToArray());
    using (var memoryArc = Open("memory.rar"))
    {
        foreach (int response in new[] { 1, 4, -1 })
        {
            bool asked = false;
            using var memoryJob = new ArchiveJob(e => { if (e.Kind == ArchiveEventKind.Memory) { asked = e.Size1 > e.Size2; return new(response); } return new(); });
            memoryJob.SetMemoryLimit(1);
            var outcome = memoryArc.Extract(memoryArc.ReadEntries().Select(e => e.Index), "", memoryJob, test: true);
            Check("real decoder memory request response " + response, asked && (response == 1 ? outcome.Succeeded : response == -1 ? outcome.Cancelled : !outcome.Succeeded && outcome.Issues.Any(e => e.Code == 0x101)));
        }
    }
    using (var job = new ArchiveJob(_ => throw new InvalidOperationException("callback fixture")))
        Check("managed exception contained at ABI", NativeArchive.Open(Path.Combine(root, "encrypted.7z"), job).Result.Cancelled && job.CallbackError != null);
    File.WriteAllText(Path.Combine(root, "not-archive.7z"), "not an archive");
    using (var job = new ArchiveJob(_ => new())) Check("invalid archive has explicit failure", NativeArchive.Open(Path.Combine(root, "not-archive.7z"), job).Result.HResult != 0);
    // Corrupt stored payload, preserving header/index, to exercise item errors.
    byte[] corrupt = File.ReadAllBytes(Path.Combine(root, "sample.7z")); corrupt[100000] ^= 0xff;
    File.WriteAllBytes(Path.Combine(root, "corrupt.7z"), corrupt);
    using (var damaged = Open("corrupt.7z"))
    using (var job = new ArchiveJob(_ => new()))
    {
        var result = damaged.Extract(damaged.ReadEntries().Select(e => e.Index), "", job, test: true);
        Check("item error prevents false success", !result.Succeeded && result.Issues.Count > 0);
    }
    using (var tar = new TarWriter(File.Create(Path.Combine(root, "large-100000.tar")), TarEntryFormat.Ustar))
        for (int i = 0; i < 100_000; i++) tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, $"folder/file-{i:D6}.txt"));
    var archiveWatch = Stopwatch.StartNew();
    using (var large = Open("large-100000.tar"))
    {
        var largeItems = large.ReadEntries();
        Check("real C++ archive list returns 100000 typed entries", largeItems.Count == 100_000 && largeItems[^1].Index == 99_999);
        Console.WriteLine($"MEASURE real archive open/list: {archiveWatch.Elapsed.TotalMilliseconds:F1} ms");
        File.WriteAllText(Path.Combine(root, "large-archive.json"), JsonSerializer.Serialize(new { count = largeItems.Count, elapsedMs = archiveWatch.Elapsed.TotalMilliseconds, workingSet = Process.GetCurrentProcess().WorkingSet64 }));
        using var job = new ArchiveJob(_ => new());
        job.Cancel();
        try { large.ReadEntries(job); Check("cancelled listing rejected", false); }
        catch (System.Runtime.InteropServices.COMException error) { Check("cancelled listing rejected", error.HResult == unchecked((int)0x80004004)); }
    }
    File.WriteAllText(Path.Combine(root, "checks.json"), JsonSerializer.Serialize(new { root, checks }, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine(root);
}
catch
{
    File.WriteAllText(Path.Combine(root, "checks.json"), JsonSerializer.Serialize(new { root, checks }, new JsonSerializerOptions { WriteIndented = true }));
    throw;
}

void CheckTemporaryCopies()
{
    string catalogPath = Path.Combine(root, "temporary-catalog");
    string work = Path.Combine(root, "временные копии");
    var catalog = new TemporaryCopies(catalogPath);
    using var job = new ArchiveJob(_ => new());
    var file = new ArchiveEntry(0, "One.txt", false, 1, 1, null);
    bool collision = false;
    try { ArchiveClipboard.Describe([file, file with { Index = 1, Path = "one.txt" }], "", job); }
    catch (InvalidDataException) { collision = true; }
    Check("case-insensitive duplicate archive leaves cannot overwrite one another in clipboard staging", collision);
    var copy = new ArchiveTemporaryFile("запись.txt", work);
    File.WriteAllText(copy.Path, "working copy");
    string journal = Path.Combine(copy.DirectoryPath, "recovery.json");
    File.WriteAllText(journal, "recovery information");
    string other = Directory.CreateDirectory(Path.Combine(work, Guid.NewGuid().ToString("N"))).FullName;
    string unrelated = Path.Combine(other, "item.txt");
    File.WriteAllText(unrelated, "unrelated");
    void ExpectDenied(TemporaryCopy entry, string label)
    {
        try { catalog.Delete(entry); Check(label, false); }
        catch (IOException) { Check(label, File.Exists(copy.Path) && File.Exists(journal)); }
    }

    TemporaryCopy entry;
    using (catalog.Track(copy, "запись.txt", "source.7z", recovery: true))
    {
        entry = new TemporaryCopies(catalogPath).Read(job).Single();
        Check("temporary catalog lists only copies tracked in this profile", entry.Path == copy.Path && entry.Recovery);
        ExpectDenied(entry, "a live archive-editor handoff blocks cleanup");
    }
    using (File.OpenRead(copy.Path))
        ExpectDenied(entry, "a working copy open in the external app stays intact");
    string extra = Path.Combine(copy.DirectoryPath, "unrelated.txt");
    File.WriteAllText(extra, "retain");
    ExpectDenied(entry, "unexpected file in recovery folder blocks cleanup");
    File.Delete(extra);
    catalog.Delete(entry);
    Check("confirmed cleanup removes only the owned copy and its journal",
        !Directory.Exists(copy.DirectoryPath) && catalog.Read(job).Length == 0 && File.ReadAllText(unrelated) == "unrelated");
}

void CheckChecksumFiles()
{
    string folder = Directory.CreateDirectory(Path.Combine(root, "checksum-files")).FullName;
    string first = Path.Combine(folder, "данные [1].txt");
    File.WriteAllText(first, "one");
    string nested = Directory.CreateDirectory(Path.Combine(folder, "папка")).FullName;
    string second = Path.Combine(nested, "second.txt");
    File.WriteAllText(second, "two");
    string manifest = Path.Combine(folder, "files.sha256");
    using (var job = new ArchiveJob(_ => new()))
    {
        var created = ChecksumFiles.Create(manifest, [first, nested], job);
        Check($"write a SHA256 checksum file (0x{created.HResult:X8}, {string.Join(" / ", created.Issues.Select(e => e.Path1))})",
            created.Succeeded && File.Exists(manifest));
        Check("original 7-Zip verifies the checksum file generated by Arkvello", Original7Zip("t", "-thash", manifest) == 0);
    }
    using (var job = new ArchiveJob(_ => new()))
        Check("verify every checksum with Unicode and nested paths", ChecksumFiles.Verify(manifest, job).Succeeded);
    string noExtension = Path.Combine(folder, "SHA256SUMS");
    File.Copy(manifest, noExtension);
    using (var job = new ArchiveJob(_ => new()))
        Check("explicit checksum command supports the common SHA256SUMS filename", ChecksumFiles.Verify(noExtension, job).Succeeded);
    using (var job = new ArchiveJob(_ => new()))
    {
        string original = File.ReadAllText(manifest);
        bool conflict = false;
        try { ChecksumFiles.Create(manifest, [first], job); }
        catch (IOException) { conflict = true; }
        Check("checksum generation never replaces an existing manifest", conflict && File.ReadAllText(manifest) == original);
    }
    File.WriteAllText(second, "changed");
    using (var job = new ArchiveJob(_ => new()))
        Check("changed input reports a checksum mismatch", !ChecksumFiles.Verify(manifest, job).Succeeded && job.Issues.Any());
    File.Delete(second);
    using (var job = new ArchiveJob(_ => new()))
        Check("missing input reports an issue", !ChecksumFiles.Verify(manifest, job).Succeeded && job.Issues.Any());
}

void CheckBenchmark()
{
    const uint threads = 1;
    const ulong dictionary = 256 * 1024;
    const int abort = unchecked((int)0x80004004);
    Check("benchmark memory estimate distinguishes the test modes",
        NativeApi.av_bench_memory(threads, dictionary, 1) > NativeApi.av_bench_memory(threads, dictionary, 0) &&
        NativeApi.av_bench_memory(0, dictionary, 0) == 0);

    foreach (int total in new[] { 0, 1 })
    {
        var events = new List<ArchiveEvent>();
        using var job = new ArchiveJob(e => { events.Add(e); return new(); });
        int hr = NativeApi.av_bench(job, threads, dictionary, 1, total);
        var log = events.Where(e => e.Kind == ArchiveEventKind.BenchmarkLog).Select(e => e.Path1).ToArray();
        File.WriteAllLines(Path.Combine(root, total == 0 ? "bench-lzma.log" : "bench-total.log"), log);
        if (total == 0)
        {
            var phases = events.Where(e => e.Kind == ArchiveEventKind.BenchmarkSample).ToArray();
            Check("LZMA benchmark emits final compression and decompression measurements",
                hr == 0 && phases.Select(e => e.Code).SequenceEqual([0u, 1u]) && phases.All(e => e.Size1 > 0 && e.Size2 > 0));
        }
        else
            Check("total benchmark completes with codec, hash and total rows", hr == 0 &&
                log.Any(line => line.TrimStart().StartsWith("LZMA", StringComparison.OrdinalIgnoreCase)) &&
                log.Any(line => line.TrimStart().StartsWith("SHA256", StringComparison.OrdinalIgnoreCase)) &&
                log.Any(line => line.TrimStart().StartsWith("Tot:", StringComparison.Ordinal)));
    }

    ArchiveJob? stop = null;
    using (stop = new ArchiveJob(e =>
    {
        if (e.Kind == ArchiveEventKind.BenchmarkLog && e.Path1.Contains("CPU Freq", StringComparison.Ordinal)) stop!.Cancel();
        return new();
    }))
        Check("benchmark cancels cooperatively during frequency measurement",
            NativeApi.av_bench(stop, threads, dictionary, 1, 0) == abort);
}
