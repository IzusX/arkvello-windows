using System.Text.Json;
using Arkvello.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;

namespace Arkvello;

public sealed partial class MainWindow
{
    // Application-owned integration checks, not injected user input. All file
    // mutations use a new fixture directory. Clipboard readback is opt-in.
    private async Task VerifyStage4(string evidenceDirectory)
    {
        var results = new List<object>();
        string output = Path.GetFullPath(evidenceDirectory);
        string fixture = Path.Combine(output, "files-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixture);
        void Record(string name, bool passed)
        {
            results.Add(new { name, passed });
            File.WriteAllText(Path.Combine(output, "client-checks.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
            if (!passed) throw new InvalidOperationException(name);
        }
        async Task FocusItem(string path)
        {
            await Task.Delay(120); list.UpdateLayout();
            var item = entries.Single(e => e.FullPath == path);
            list.SelectedItem = item; lastCurrentItem = item;
            list.ScrollIntoView(item); list.UpdateLayout();
            if (list.ContainerFromItem(item) is Control container) container.Focus(FocusState.Programmatic);
            UpdateStatus();
        }
        try
        {
            string original = FileSystemOperations.Create(fixture, "длинное имя Ω для переименования.txt", false);
            File.WriteAllText(original, "stage 4 real file");
            string occupied = FileSystemOperations.Create(fixture, "occupied.txt", false);
            File.WriteAllText(occupied, "untouched");
            await Navigate(fixture, false); await FocusItem(original);
            Record("filesystem commands enabled in directory", CopyToButton.IsEnabled && MoveToButton.IsEnabled && DeleteButton.IsEnabled && RenameMenu.IsEnabled && AddToArchiveButton.IsEnabled && ExtractButton.IsEnabled);
            BeginRename();
            var item = CurrentItem()!;
            Record("inline editor contains the real name and selects its stem", renameBox != null && renameBox.Text == item.Name && renameBox.SelectedText == Path.GetFileNameWithoutExtension(item.Name));
            var editor = renameBox!; editor.Text = "invalid:name.txt";
            bool invalid = await CommitRename(item, editor);
            Record("invalid inline rename keeps editor input and original", !invalid && ReferenceEquals(renameBox, editor) && editor.Text == "invalid:name.txt" && File.Exists(original));
            editor.Text = "occupied.txt";
            bool collision = await CommitRename(item, editor);
            Record("inline collision keeps both originals and editor", !collision && ReferenceEquals(renameBox, editor) && File.ReadAllText(occupied) == "untouched" && File.Exists(original));
            editor.Text = "переименован Ω.txt";
            bool renamed = await CommitRename(item, editor);
            string renamedPath = Path.Combine(fixture, "переименован Ω.txt");
            await Task.Delay(150); list.UpdateLayout();
            Record("inline commit refreshes selection and file bytes", renamed && renameBox == null && !File.Exists(original) && File.ReadAllText(renamedPath) == "stage 4 real file" && list.SelectedItem is Models.FileEntry selected && selected.FullPath == renamedPath);
            foreach (string mode in new[] { "Details", "List", "SmallIcons", "LargeIcons" })
            {
                view = mode; BuildList(); await FocusItem(renamedPath); BeginRename();
                await Task.Delay(100); list.UpdateLayout();
                Record("inline editor has a finite visible slot in " + mode, renameBox is { ActualWidth: > 0, ActualHeight: > 0 } box && double.IsFinite(box.ActualWidth));
                renameBox!.Text = "cancelled.txt"; CancelRename(); UpdateStatus();
                Record("inline cancel preserves file in " + mode, File.Exists(renamedPath) && !File.Exists(Path.Combine(fixture, "cancelled.txt")) && renameBox == null);
            }
            view = "Details"; BuildList(); await FocusItem(renamedPath);
            markMode = true; list.SelectionMode = ListViewSelectionMode.Multiple;
            list.SelectedItems.Clear(); list.SelectedItems.Add(entries.Single(e => e.FullPath == occupied));
            lastCurrentItem = entries.Single(e => e.FullPath == renamedPath);
            if (list.ContainerFromItem(lastCurrentItem) is Control caret) caret.Focus(FocusState.Programmatic);
            Record("filesystem operation selection uses marks before caret", OperatedFiles().Length == 1 && OperatedFiles()[0].FullPath == occupied && CurrentItem()?.FullPath == renamedPath);
            await RefreshView(); await Task.Delay(150);
            Record("filesystem refresh retains marks and independent caret", OperatedFiles().Length == 1 && OperatedFiles()[0].FullPath == occupied && CurrentItem()?.FullPath == renamedPath);
            markMode = false; list.SelectionMode = ListViewSelectionMode.Extended;
            string target = Directory.CreateDirectory(Path.Combine(fixture, "destination")).FullName;
            var copy = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            copy.SetStorageItems(await StorageItems([renamedPath]));
            var copied = await PasteFiles(copy.GetView(), target);
            Record("StorageItems paste uses real upstream copy without system clipboard", copied?.Succeeded == true && File.ReadAllText(Path.Combine(target, Path.GetFileName(renamedPath))) == "stage 4 real file" && File.Exists(renamedPath));
            var drag = ShellFileDrag.CreateData(fixture, [renamedPath, occupied]);
            try { Record("OLE drop target registers and outbound Shell object supplies the file list", shellDrag != null && ShellFileDrag.ContainsFiles(drag)); }
            finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(drag); }
            string moveTarget = Directory.CreateDirectory(Path.Combine(fixture, "move-destination")).FullName;
            var move = new DataPackage { RequestedOperation = DataPackageOperation.Move };
            move.SetStorageItems(await StorageItems([Path.Combine(target, Path.GetFileName(renamedPath))]));
            var moved = await PasteFiles(move.GetView(), moveTarget);
            Record("StorageItems move paste retains bytes and removes only source", moved?.Succeeded == true && !File.Exists(Path.Combine(target, Path.GetFileName(renamedPath))) && File.ReadAllText(Path.Combine(moveTarget, Path.GetFileName(renamedPath))) == "stage 4 real file");
            var unsupported = new DataPackage(); unsupported.SetText("not a file list");
            try { await PasteFiles(unsupported.GetView(), target); Record("text paste cannot invoke a file operation", false); }
            catch (NotSupportedException) { Record("text paste cannot invoke a file operation", !busy && !configuring); }
            var notArchive = await OpenArchive(renamedPath, false, quietNotArchive: true);
            Record("plain file reaches explicit non-archive result without launching an app", notArchive?.HResult == 1 && archiveSession == null && directory == fixture && !busy);
            await VerifyShellIcons(fixture, renamedPath, target, Record);
            foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
            {
                WindowHost.RequestedTheme = theme; RefreshColors(); await FocusItem(renamedPath); Notice.IsOpen = false;
                await Task.Delay(120);
                var bitmap = new RenderTargetBitmap(); await bitmap.RenderAsync(WindowHost);
                var pixels = await bitmap.GetPixelsAsync();
                using var file = new FileStream(Path.Combine(output, $"{theme}-files.png"), FileMode.Create, FileAccess.ReadWrite);
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, file.AsRandomAccessStream());
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels.ToArray()); await encoder.FlushAsync();
                Record("filesystem controls render in " + theme, CopyToButton.ActualWidth > 0 && CopyToButton.IsEnabled && list.ActualHeight > 0);
            }
            await OpenArchive(Path.Combine(AppContext.BaseDirectory, "7z.dll"), false);
            Record("archive context cannot enable filesystem mutations", archiveSession != null && !FilesystemReady && !CopyToButton.IsEnabled && !MoveToButton.IsEnabled && !DeleteButton.IsEnabled && !RenameMenu.IsEnabled);
            Record("archive rows keep native Fluent fallback and make no shell requests", activePanel.RefreshIcons == null);
            await VerifyPanels(output, fixture, renamedPath, target, Record);
            await VerifyFileNavigationAndSelection(fixture, Record);
            await VerifyFavorites(fixture, Record);
            await VerifyShellDrop(fixture, target, Record);
            await VerifyArchiveCommands(fixture, Record);
            await VerifyArchiveDrag(fixture, Record);
            await VerifyCloseDuringTransfer(fixture, Record);
        }
        catch (Exception error) { results.Add(new { name = "unexpected failure", passed = false, error = error.ToString() }); Environment.ExitCode = 1; }
        finally
        {
            File.WriteAllText(Path.Combine(output, "client-checks.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
            if (!closing) RequestClose();
        }
    }

    private async Task VerifyFavorites(string fixture, Action<string, bool> record)
    {
        string target = Directory.CreateDirectory(Path.Combine(fixture, "Избранное Ω")).FullName;
        string archivePath = Path.Combine(target, "outer.zip");
        using (var outer = System.IO.Compression.ZipFile.Open(archivePath, System.IO.Compression.ZipArchiveMode.Create))
        using (var stream = outer.CreateEntry("nested Ω.zip").Open())
        using (var inner = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create))
        using (var file = new StreamWriter(inner.CreateEntry("папка Ω/file.txt").Open()))
            file.Write("bookmark fixture");

        await Navigate(target);
        SaveFavorite(1);
        await Navigate(fixture);
        await OpenFavorite(1);
        record("a numbered favorite opens the saved Unicode folder in the active pane",
            archiveSession == null && directory == target && history.Peek().Path == fixture);

        await OpenArchive(archivePath, true);
        await OpenNestedArchive(entries.Single(item => item.Name == "nested Ω.zip"));
        FlatArchiveMenu.IsChecked = true;
        OnFlatArchive(FlatArchiveMenu, new RoutedEventArgs());
        record("flat archive view keeps the session index and displays the full relative path",
            entries.Single() is { Name: "папка Ω/file.txt", IsDirectory: false, ArchiveIndex: { } index } &&
            archiveSession!.Entries.Single(e => e.Index == index).Path.Replace('\\', '/') == "папка Ω/file.txt");
        FlatArchiveMenu.IsChecked = false;
        OnFlatArchive(FlatArchiveMenu, new RoutedEventArgs());
        await OpenItem(entries.Single(item => item.IsDirectory && item.Name == "папка Ω"));
        SaveFavorite(2);
        await Navigate(fixture);
        await OpenFavorite(2);
        record("an archive favorite reopens the nested archive and its exact internal folder",
            archiveSession?.Parent?.RootPath == archivePath && archivePrefix == "папка Ω/" &&
            entries.Single().Name == "file.txt" && history.Peek().Path == fixture);

        var current = archiveSession;
        SetFavorite(3, favorites[2]! with { Prefix = "missing/" });
        await OpenFavorite(3);
        record("a missing archive favorite keeps the original session, folder and navigation history",
            ReferenceEquals(archiveSession, current) && archivePrefix == "папка Ω/" && history.Peek().Path == fixture && Notice.IsOpen);
        await GoBack();
        record("back from a favorite restores the previous filesystem folder", directory == fixture && archiveSession == null);
    }

    private async Task VerifyArchiveCommands(string fixture, Action<string, bool> record)
    {
        static IEnumerable<T> FindControls<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); ++i)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T match) yield return match;
                foreach (var descendant in FindControls<T>(child)) yield return descendant;
            }
        }
        static void Invoke(Button button)
        {
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
        }
        static void InvokeDialogButton(ContentDialog dialog, string text) =>
            Invoke(FindControls<Button>(dialog).Single(button => Equals(button.Content, text)));
        async Task<ContentDialog> WaitForDialog(string title)
        {
            for (int i = 0; i < 160; ++i)
            {
                if (currentDialog is { } dialog && Equals(dialog.Title, title) && dialog.ActualHeight > 0)
                {
                    await Task.Delay(200);
                    return dialog;
                }
                await Task.Delay(25);
            }
            throw new InvalidOperationException("Expected dialog was not shown: " + title + ". " + Notice.Message);
        }
        async Task WaitUntilReady()
        {
            for (int i = 0; (busy || configuring || currentDialog != null) && i < 160; ++i) await Task.Delay(25);
        }
        var helpTask = ShowHelp();
        var help = await WaitForDialog("Работа с Arkvello");
        record("offline help contains archive and panel shortcuts", FindControls<TextBlock>(help).Any(t => t.Text.Contains("F9")));
        InvokeDialogButton(help, "Закрыть");
        await helpTask;

        string shell = Directory.CreateDirectory(Path.Combine(fixture, "Explorer & файлы")).FullName;
        string[] selection = [Path.Combine(shell, "первый [1].txt"), Path.Combine(shell, "second & 100%.txt")];
        foreach (string path in selection) File.WriteAllText(path, Path.GetFileName(path));
        async Task ShellCheck(string verb, params string[] paths)
        {
            var operation = RunShellAction(verb, paths);
            InvokeDialogButton(await WaitForDialog("Операция завершена"), "Закрыть");
            await operation;
        }
        await ShellCheck("7z", selection);
        string created = Path.Combine(shell, "Explorer & файлы.7z");
        await ShellCheck("test", created);
        await ShellCheck("to", created);
        record("Explorer 7z creates, tests and extracts the exact two selected files", selection.All(path =>
            File.ReadAllText(Path.Combine(shell, "Explorer & файлы", Path.GetFileName(path))) == File.ReadAllText(path)));
        await ShellCheck("zip", selection[0]);
        string unpack = Directory.CreateDirectory(Path.Combine(shell, "unpack")).FullName;
        string moved = Path.Combine(unpack, "test.zip");
        File.Move(Path.ChangeExtension(selection[0], ".zip"), moved);
        await ShellCheck("here", moved);
        record("Explorer ZIP and Extract Here preserve the full Unicode name and contents",
            File.ReadAllText(Path.Combine(unpack, Path.GetFileName(selection[0]))) == File.ReadAllText(selection[0]));
        await ShellCheck("checksum", selection);
        await ShellCheck("verify", Path.Combine(shell, "checksums.sha256"));
        record("Explorer creates and verifies a multi-file checksum manifest", File.Exists(Path.Combine(shell, "checksums.sha256")));
        try { await RunShellAction("zip", [selection[0], moved]); record("mixed folders rejected", false); }
        catch (IOException) { record("Explorer rejects mixed folders before creating an output", true); }
        record("dot names cannot escape the extraction folder", ExtractedFolderName("...zip") == "Archive");

        string folder = Directory.CreateDirectory(Path.Combine(fixture, "archive-commands")).FullName;
        string input = Path.Combine(folder, "файл Ω.txt");
        File.WriteAllText(input, "stage 5 file bytes");
        await Navigate(folder, false);
        list.SelectedItem = entries.Single(e => e.FullPath == input);
        UpdateStatus();
        var hashing = ShowHashes("SHA256");
        var hashes = await WaitForDialog("Контрольные суммы");
        string expectedHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(input))).ToLowerInvariant();
        var hashField = FindControls<TextBox>(hashes).Single();
        record("Checksum dialog shows the selected Unicode file and a copyable SHA256 digest",
            HashesMenu.Items.Count == 11 && hashes.PrimaryButtonText == "Копировать" &&
            hashField.IsReadOnly && hashField.Text.Contains("SHA256: " + expectedHash, StringComparison.Ordinal) &&
            hashField.Text.Contains(Path.GetFileName(input), StringComparison.Ordinal));
        bool verifyClipboard = Environment.GetEnvironmentVariable("ARKVELLO_VERIFY_HASH_CLIPBOARD") == "1";
        string hashText = hashField.Text;
        InvokeDialogButton(hashes, verifyClipboard ? "Копировать" : "Закрыть");
        await hashing;
        if (verifyClipboard)
            record("Copy button puts the complete checksum report on the Windows clipboard",
                await Clipboard.GetContent().GetTextAsync() == hashText);
        var bench = ShowBenchmark(false, milliseconds: 1);
        var benchmark = await WaitForDialog("Тест производительности");
        FindControls<NumberBox>(benchmark).Single(control => Equals(control.Header, "Потоки")).Value = 1;
        FindControls<ComboBox>(benchmark).Single(control => Equals(control.Header, "Словарь")).SelectedIndex = 0;
        var startBench = FindControls<Button>(benchmark).Single(button => Equals(button.Content, "Запустить"));
        var stopBench = FindControls<Button>(benchmark).Single(button => Equals(button.Content, "Остановить"));
        async Task WaitForBenchmark()
        {
            for (int i = 0; i < 400 && !startBench.IsEnabled; i++) await Task.Delay(25);
        }
        Invoke(startBench);
        for (int i = 0; i < 40 && !stopBench.IsEnabled; i++) await Task.Delay(25);
        record("benchmark runs off the UI thread with settings locked", stopBench.IsEnabled && !startBench.IsEnabled);
        Invoke(stopBench);
        await WaitForBenchmark();
        record("stopping the benchmark enables a fresh run",
            startBench.IsEnabled && Equals(startBench.Content, "Повторить") &&
            FindControls<TextBlock>(benchmark).Any(control => control.Text == "Тест остановлен."));
        Invoke(startBench);
        for (int i = 0; i < 40 && startBench.IsEnabled; i++) await Task.Delay(25);
        await WaitForBenchmark();
        record("restarted benchmark reports real compression and decompression results",
            startBench.IsEnabled && FindControls<TextBlock>(benchmark).Any(control => control.Text == "Тест завершён.") &&
            FindControls<TextBlock>(benchmark).Any(control => control.Text.Contains("Сжатие ·", StringComparison.Ordinal) &&
                control.Text.Contains("Распаковка ·", StringComparison.Ordinal) && control.Text.Contains("MIPS", StringComparison.Ordinal)) &&
            FindControls<TextBox>(benchmark).Any(control => control.Text.Contains("Compiler:", StringComparison.Ordinal)));
        InvokeDialogButton(benchmark, "Закрыть");
        await bench;

        bench = ShowBenchmark(true, milliseconds: 1);
        benchmark = await WaitForDialog("Тест всех методов");
        FindControls<NumberBox>(benchmark).Single(control => Equals(control.Header, "Потоки")).Value = 1;
        FindControls<ComboBox>(benchmark).Single(control => Equals(control.Header, "Словарь")).SelectedIndex = 0;
        startBench = FindControls<Button>(benchmark).Single(button => Equals(button.Content, "Запустить"));
        Invoke(startBench);
        for (int i = 0; i < 40 && startBench.IsEnabled; i++) await Task.Delay(25);
        await WaitForBenchmark();
        var benchLog = FindControls<TextBox>(benchmark).Single(control => Equals(control.Header, "Журнал 7-Zip"));
        record("total benchmark dialog reports codec, hash and summary rows",
            startBench.IsEnabled && benchLog.Text.Contains("LZMA", StringComparison.Ordinal) &&
            benchLog.Text.Contains("SHA256", StringComparison.Ordinal) && benchLog.Text.Contains("Tot:", StringComparison.Ordinal) &&
            FindControls<TextBlock>(benchmark).Any(control => control.Text == "Тест завершён."));
        var fullSize = AppWindow.Size;
        try
        {
            AppWindow.Resize(new Windows.Graphics.SizeInt32(670, 500));
            await Task.Delay(180);
            record("resized benchmark remains readable and can be closed",
                benchLog.ActualWidth > 100 && benchLog.ActualHeight > 40 &&
                FindControls<Button>(benchmark).Any(button => Equals(button.Content, "Закрыть") && button.ActualWidth > 0));
        }
        finally { AppWindow.Resize(fullSize); }
        InvokeDialogButton(benchmark, "Закрыть");
        await bench;
        Invoke(AddToArchiveButton);
        var add = await WaitForDialog("Добавить в архив");
        var format = FindControls<ComboBox>(add).Single(c => Equals(c.Header, "Формат"));
        ArchiveWriteFormat FindFormat(string name) => format.Items.Cast<ArchiveWriteFormat>()
            .Single(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var level = FindControls<ComboBox>(add).Single(c => Equals(c.Header, "Уровень сжатия"));
        level.SelectedIndex = 7;
        format.SelectedItem = FindFormat("xz");
        const string xzBlockHeader = "Размер блока XZ";
        FindControls<Expander>(add).Single().IsExpanded = true;
        await Task.Delay(250);
        record("XZ supports levels 1 through 9, block size and WinUI memory estimates",
            level.Items.Count == 9 && level.Items.Cast<string>().First().StartsWith("1 ", StringComparison.Ordinal) &&
            FindControls<TextBox>(add).Any(c => Equals(c.Header, xzBlockHeader) && c.IsEnabled) &&
            FindControls<TextBlock>(add).Any(c => c.Text.StartsWith("Память при сжатии", StringComparison.Ordinal)));
        format.SelectedItem = FindFormat("7z");
        record("Switching formats restores the 7z compression level", level.SelectedIndex == 7);
        format.SelectedItem = FindFormat("zip");
        var precision = FindControls<ComboBox>(add).Single(c => Equals(c.Header, "Точность времени"));
        precision.SelectedIndex = 2;
        record("ZIP Unix precision disables NTFS creation and access time options",
            FindControls<ComboBox>(add).Count(c => (Equals(c.Header, "Дата создания") || Equals(c.Header, "Дата доступа")) && !c.IsEnabled) == 2);
        string zip = Path.ChangeExtension(input, ".zip");
        record("Add dialog changes archive extension with the selected format",
            FindControls<TextBox>(add).Single(c => Equals(c.Header, "Путь к архиву")).Text == zip);
        InvokeDialogButton(add, "Сжать");
        InvokeDialogButton(await WaitForDialog("Операция завершена"), "Закрыть");
        await WaitUntilReady();
        record("Add toolbar command creates ZIP and updates the file list", File.Exists(zip) && entries.Any(e => e.FullPath == zip));

        list.SelectedItem = entries.Single(e => e.FullPath == zip);
        UpdateStatus();
        Invoke(ExtractButton);
        var extract = await WaitForDialog("Извлечение");
        string output = Path.Combine(folder, "extracted");
        FindControls<TextBox>(extract).Single(c => Equals(c.Header, "Папка назначения")).Text = output;
        InvokeDialogButton(extract, "Извлечь");
        InvokeDialogButton(await WaitForDialog("Операция завершена"), "Закрыть");
        await WaitUntilReady();
        record("Extract toolbar command unpacks a selected archive from filesystem",
            File.ReadAllText(Path.Combine(output, Path.GetFileName(input))) == File.ReadAllText(input));

        await Navigate(folder, false);
        list.SelectedItem = entries.Single(e => e.FullPath == input);
        UpdateStatus();
        var createChecksum = CreateChecksumFile();
        var createChecksumDialog = await WaitForDialog("Создать файл SHA-256");
        string checksumPath = input + ".sha256";
        InvokeDialogButton(createChecksumDialog, "Создать");
        InvokeDialogButton(await WaitForDialog("Операция завершена"), "Закрыть");
        await createChecksum;
        record("checksum file command publishes SHA256 for the selected Unicode file and selects the output",
            File.ReadAllText(checksumPath).Contains(expectedHash, StringComparison.OrdinalIgnoreCase) &&
            list.SelectedItem is Models.FileEntry checksumFile && checksumFile.FullPath == checksumPath);
        var verifyChecksum = VerifyChecksumFile();
        var verification = await WaitForDialog("Операция завершена");
        record("verification through the checksum command reports success",
            FindControls<TextBox>(verification).Single().Text.Contains("Ошибок не обнаружено", StringComparison.Ordinal));
        InvokeDialogButton(verification, "Закрыть");
        await verifyChecksum;
        list.SelectedItem = entries.Single(e => e.FullPath == input);
        UpdateStatus();
        var linkCommand = ShowFileLink();
        var linkDialog = await WaitForDialog("Создать ссылку");
        string linkPath = Path.Combine(folder, "жёсткая ссылка.txt");
        FindControls<TextBox>(linkDialog).Single(c => Equals(c.Header, "Путь новой ссылки")).Text = linkPath;
        InvokeDialogButton(linkDialog, "Создать");
        await linkCommand;
        record("link dialog creates a hard link with the requested Unicode path", File.Exists(linkPath) &&
            File.ReadAllText(linkPath) == File.ReadAllText(input));

        File.WriteAllText(input + ":метка", "note");
        list.SelectedItem = entries.Single(e => e.FullPath == input);
        UpdateStatus();
        var streamsCommand = ShowAlternateStreams();
        var streamsDialog = await WaitForDialog("Потоки NTFS");
        var streamList = FindControls<ListView>(streamsDialog).Single();
        record("NTFS dialog lists just the named stream and its size",
            streamList.Items.Count == 1 && streamList.Items[0] is AlternateStream { Name: "метка", Size: 4 });
        streamList.SelectedIndex = 0;
        InvokeDialogButton(streamsDialog, "Переименовать…");
        var renameStream = await WaitForDialog("Переименовать поток");
        FindControls<TextBox>(renameStream).Single(c => Equals(c.Header, "Новое имя потока")).Text = "метка Ω";
        InvokeDialogButton(renameStream, "Переименовать");
        streamsDialog = await WaitForDialog("Потоки NTFS");
        record("NTFS dialog reloads the renamed stream with its original bytes",
            FindControls<ListView>(streamsDialog).Single().Items[0] is AlternateStream { Name: "метка Ω", Size: 4 } &&
            File.ReadAllText(input + ":метка Ω") == "note");
        InvokeDialogButton(streamsDialog, "Закрыть");
        await streamsCommand;
        list.SelectedItem = entries.Single(e => e.FullPath == input);
        UpdateStatus();
        record("volume commands are available for one disk file", SplitFileMenu.IsEnabled && CombineFileMenu.IsEnabled);
        var splitting = RunFileVolumes(split: true);
        var split = await WaitForDialog("Разбить файл");
        FindControls<TextBox>(split).Single(c => Equals(c.Header, "Размер частей")).Text = "5";
        InvokeDialogButton(split, "Разбить");
        InvokeDialogButton(await WaitForDialog("Операция завершена"), "Закрыть");
        await splitting;
        string first = input + ".001";
        record("split dialog writes numbered files and selects the first part", entries.Any(e => e.FullPath == first) &&
            list.SelectedItem is Models.FileEntry part && part.FullPath == first);
        var joining = RunFileVolumes(split: false);
        var join = await WaitForDialog("Объединить части");
        string joined = Path.Combine(folder, "joined");
        FindControls<TextBox>(join).Single(c => Equals(c.Header, "Папка назначения")).Text = joined;
        InvokeDialogButton(join, "Объединить");
        InvokeDialogButton(await WaitForDialog("Операция завершена"), "Закрыть");
        await joining;
        record("combine dialog restores the original file bytes", File.ReadAllBytes(Path.Combine(joined, Path.GetFileName(input)))
            .SequenceEqual(File.ReadAllBytes(input)));
        list.SelectedItems.Clear();
        list.SelectedItems.Add(entries.Single(e => e.FullPath == input));
        list.SelectedItems.Add(entries.Single(e => e.FullPath == first));
        UpdateStatus();
        record("external compare takes the two selected exact disk paths",
            CompareFileMenu.IsEnabled && ComparePaths() is { } comparison &&
            comparison.Order(StringComparer.Ordinal).SequenceEqual(new[] { input, first }.Order(StringComparer.Ordinal)));

        await OpenArchive(zip, false);
        list.SelectedItem = entries.Single(e => e.Name == Path.GetFileName(input));
        UpdateStatus();
        var archiveHashing = ShowHashes("SHA256");
        var archiveHashes = await WaitForDialog("Контрольные суммы");
        record("archive checksum dialog matches the filesystem SHA256",
            FindControls<TextBox>(archiveHashes).Single().Text.Contains("SHA256: " + expectedHash, StringComparison.Ordinal));
        InvokeDialogButton(archiveHashes, "Закрыть");
        await archiveHashing;
        string work = Path.Combine(folder, "viewer-work");
        archiveWorkFolder = new(WorkFolderMode.Custom, work);
        viewerCommand = "\"" + Path.Combine(Environment.SystemDirectory, "fc.exe") + "\" /b \"" + input + "\"";
        var viewing = ViewCurrent();
        var viewer = await WaitForDialog("Просмотр файла");
        string temporary = Directory.EnumerateFiles(work, "*", SearchOption.AllDirectories).Single();
        record("archive viewer exports the selected member to the configured work folder",
            ViewFileMenu.IsEnabled == false && File.ReadAllBytes(temporary).SequenceEqual(File.ReadAllBytes(input)));
        InvokeDialogButton(viewer, "Удалить копию");
        await viewing;
        record("closing the archive viewer prompt removes the owned copy",
            !Directory.EnumerateFileSystemEntries(work).Any());
        var catalog = new TemporaryCopies(Path.Combine(folder, "temporary-catalog"));
        var retained = new ArchiveTemporaryFile("сохранённая копия.txt", work);
        File.WriteAllText(retained.Path, "saved edits");
        using (catalog.Track(retained, "сохранённая копия.txt", zip, recovery: true)) { }
        var temporaryCopies = ShowTemporaryCopies(catalog);
        var temporaryDialog = await WaitForDialog("Временные копии");
        record("temporary copies dialog shows the saved copy with its source archive",
            FindControls<ListView>(temporaryDialog).Single().Items.Count == 1 &&
            FindControls<TextBlock>(temporaryDialog).Any(text => text.Text.Contains(zip, StringComparison.Ordinal)));
        InvokeDialogButton(temporaryDialog, "Удалить…");
        var confirmDelete = await WaitForDialog("Удалить временную копию?");
        InvokeDialogButton(confirmDelete, "Отмена");
        temporaryDialog = await WaitForDialog("Временные копии");
        record("cancelling temporary copy deletion preserves the file", File.ReadAllText(retained.Path) == "saved edits");
        InvokeDialogButton(temporaryDialog, "Удалить…");
        InvokeDialogButton(await WaitForDialog("Удалить временную копию?"), "Удалить");
        temporaryDialog = await WaitForDialog("Временные копии");
        record("confirming temporary copy deletion removes the owned directory and refreshes the list",
            !Directory.Exists(retained.DirectoryPath) &&
            FindControls<TextBlock>(temporaryDialog).Any(text => text.Text == "Сохранённых временных копий нет."));
        InvokeDialogButton(temporaryDialog, "Закрыть");
        await temporaryCopies;
        archiveWorkFolder = new();
        viewerCommand = "";
        var properties = ShowProperties();
        var details = await WaitForDialog("Свойства");
        var propertyRows = FindControls<TextBlock>(details).ToArray();
        record("Archive properties display the selected Unicode member and native ZIP metadata",
            PropertiesMenu.IsEnabled && propertyRows.Any(row => row.Text.Contains(Path.GetFileName(input), StringComparison.Ordinal) && row.IsTextSelectionEnabled) &&
            propertyRows.Any(row => row.Text.StartsWith("CRC · ", StringComparison.Ordinal)) &&
            propertyRows.Any(row => row.Text == "Тип · zip"));
        InvokeDialogButton(details, "Закрыть");
        await properties;
        Invoke(CopyToButton);
        var copy = await WaitForDialog("Копировать из архива");
        string copied = Path.Combine(folder, "copied-member");
        FindControls<TextBox>(copy).Single(c => Equals(c.Header, "Папка назначения")).Text = copied;
        InvokeDialogButton(copy, "Копировать");
        InvokeDialogButton(await WaitForDialog("Операция завершена"), "Закрыть");
        await WaitUntilReady();
        record("Copy command copies the selected member out of the open archive",
            File.ReadAllText(Path.Combine(copied, Path.GetFileName(input))) == File.ReadAllText(input) && archiveSession?.RootPath == zip);
        string clipboardWork = Path.Combine(folder, "clipboard-work");
        archiveWorkFolder = new(WorkFolderMode.Custom, clipboardWork);
        var clipboardCatalog = new TemporaryCopies(Path.Combine(folder, "clipboard-catalog"));
        DataPackage? archiveClipboard = null;
        UpdateStatus();
        record("archive allows clipboard copy and keeps cut disabled", ClipboardCopyMenu.IsEnabled && !ClipboardCutMenu.IsEnabled);
        await CopyArchiveToClipboard(clipboardCatalog, package => archiveClipboard = package);
        if (Environment.GetEnvironmentVariable("ARKVELLO_VERIFY_ARCHIVE_SHELL_CLIPBOARD") == "1")
        {
            await VerifyArchiveShellClipboard(folder, input, clipboardCatalog, record);
            await OpenArchive(zip, false);
            list.SelectedItem = entries.Single(e => e.Name == Path.GetFileName(input));
            UpdateStatus();
        }
        await Navigate(folder, false);
        var clipboardView = archiveClipboard!.GetView();
        string clipboardDestination = Directory.CreateDirectory(Path.Combine(folder, "clipboard-paste")).FullName;
        var pasted = await PasteFiles(clipboardView, clipboardDestination);
        record("archive clipboard package pastes after the source archive closes",
            pasted?.Succeeded == true && clipboardView.RequestedOperation == DataPackageOperation.Copy &&
            File.ReadAllText(Path.Combine(clipboardDestination, Path.GetFileName(input))) == File.ReadAllText(input));
        using (var job = new ArchiveJob(_ => new()))
        {
            var clipboardCopy = clipboardCatalog.Read(job).Single();
            clipboardCatalog.Delete(clipboardCopy);
            record("deleting the retained clipboard batch leaves the archive and pasted file intact",
                !Directory.Exists(clipboardCopy.Folder) && File.Exists(zip) &&
                File.ReadAllText(Path.Combine(clipboardDestination, Path.GetFileName(input))) == File.ReadAllText(input));
        }
        archiveWorkFolder = new();
        await OpenArchive(zip, false);
        list.SelectedItem = entries.Single(e => e.Name == Path.GetFileName(input));
        UpdateStatus();
        Invoke(DeleteButton);
        InvokeDialogButton(await WaitForDialog("Удалить из архива?"), "Удалить");
        await WaitUntilReady();
        record("Delete toolbar command rewrites and reopens an empty archive with recovery backup",
            archiveSession?.RootPath == zip && entries.Count == 0 && Directory.GetFiles(folder, ".arkvello-*.backup").Length == 1);
        properties = ShowProperties();
        details = await WaitForDialog("Свойства");
        record("An empty archive can display its properties with no selected row",
            FindControls<TextBlock>(details).Any(row => row.Text == "Файлов · 0"));
        InvokeDialogButton(details, "Закрыть");
        await properties;
    }

    private async Task VerifyArchiveShellClipboard(string folder, string source, TemporaryCopies catalog, Action<string, bool> record)
    {
        if (CountClipboardFormats() != 0)
            throw new InvalidOperationException("The optional Explorer paste check requires an empty clipboard.");
        uint initial = GetClipboardSequenceNumber();
        uint published = initial;
        TemporaryCopy? copy = null;
        try
        {
            await CopyArchiveToClipboard(catalog);
            published = GetClipboardSequenceNumber();
            if (published == initial)
            {
                record("native OLE clipboard exposes the archive copy as CF_HDROP", false);
                return;
            }
            using (var job = new ArchiveJob(_ => new())) copy = catalog.Read(job).First();
            Marshal.ThrowExceptionForHR(OleGetClipboard(out var actual));
            try
            {
                record("native OLE clipboard exposes the archive copy as CF_HDROP", published != initial &&
                    actual != null && ShellFileDrag.ContainsFiles(actual) && await ClipboardUsesCopy(copy));
            }
            finally { if (actual != null) Marshal.ReleaseComObject(actual); }
            await Navigate(folder, false);
            string destination = Directory.CreateDirectory(Path.Combine(folder, "explorer-clipboard")).FullName;
            string pasted = Path.Combine(destination, Path.GetFileName(source));
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", throwOnError: true)!)!;
            try { shell.NameSpace(destination).Self.InvokeVerb("paste"); }
            finally { Marshal.ReleaseComObject(shell); }
            for (int i = 0; i < 80 && !File.Exists(pasted); i++) await Task.Delay(50);
            record("Explorer runs its Paste verb after Arkvello closes the archive",
                File.Exists(pasted) && File.ReadAllBytes(pasted).SequenceEqual(File.ReadAllBytes(source)));
        }
        finally
        {
            for (int attempt = 0; copy != null && await ClipboardUsesCopy(copy); ++attempt)
            {
                try { Clipboard.Clear(); }
                catch (COMException) when (attempt < 5) { await Task.Delay(100); }
                if (attempt == 5) throw new IOException("Explorer did not release the test clipboard.");
            }
            if (copy != null && !await ClipboardUsesCopy(copy)) catalog.Delete(copy);
        }
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int OleGetClipboard([MarshalAs(UnmanagedType.Interface)] out IDataObject? data);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int CountClipboardFormats();

    private async Task VerifyShellDrop(string fixture, string destination, Action<string, bool> record)
    {
        string sources = Directory.CreateDirectory(Path.Combine(fixture, "ole-sources")).FullName;
        string copy = Path.Combine(sources, "copy Ω.txt");
        string move = Path.Combine(sources, "move.txt");
        File.WriteAllText(copy, "shell copy");
        File.WriteAllText(move, "shell move");
        await NavigateDirectory(activePanel, fixture, remember: false, refresh: true);
        var folder = entries.Single(item => item.FullPath == destination);
        list.ScrollIntoView(folder);
        list.UpdateLayout();
        if (list.ContainerFromItem(folder) is not FrameworkElement row || WindowHost.XamlRoot is not { } root || shellDrag == null)
            throw new InvalidOperationException("Could not realize the OLE drop test folder.");

        var point = row.TransformToVisual(WindowHost).TransformPoint(new(28, row.ActualHeight / 2));
        var pixels = new Windows.Foundation.Point(point.X * root.RasterizationScale, point.Y * root.RasterizationScale);
        fileDragInProgress = true;
        try
        {
            foreach (string source in new[] { copy, move })
            {
                bool moving = source == move;
                string expected = Path.Combine(destination, Path.GetFileName(source));
                var data = ShellFileDrag.CreateData(sources, [source]);
                try { shellDrag.DropForVerification(data, pixels, moving); }
                finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(data); }
                for (int i = 0; i < 60 && (!File.Exists(expected) || moving && File.Exists(source)); ++i)
                    await Task.Delay(25);
                record(moving ? "OLE Shell move reaches the folder row and removes only its source"
                    : "OLE Shell copy reaches the folder row and preserves the Unicode source",
                    File.Exists(expected) && File.Exists(source) != moving &&
                    File.ReadAllText(expected) == (moving ? "shell move" : "shell copy"));
            }
        }
        finally { fileDragInProgress = false; }
    }

    private async Task VerifyArchiveDrag(string fixture, Action<string, bool> record)
    {
        string folder = Directory.CreateDirectory(Path.Combine(fixture, "archive-drag")).FullName;
        string destination = Directory.CreateDirectory(Path.Combine(folder, "destination")).FullName;
        string zip = Path.Combine(folder, "source.zip");
        using (var container = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        {
            foreach (var (name, value) in new[] { ("один Ω.txt", "one"), ("папка/внутри.txt", "two") })
            {
                using var writer = new StreamWriter(container.CreateEntry(name).Open());
                writer.Write(value);
            }
        }
        var source = activePanel;
        await SetTwoPanels(true);
        var recipient = OtherPanel;
        await NavigateDirectory(recipient, folder, remember: false);
        await OpenArchive(zip, false);
        var session = archiveSession ?? throw new InvalidOperationException("Could not open drag test archive.");
        var choices = entries.ToArray();
        string work = Path.Combine(folder, "work");
        archiveWorkFolder = new(WorkFolderMode.Custom, work);
        var catalog = new TemporaryCopies(Path.Combine(folder, "catalog"));
        try
        {
            bool handedOff = false;
            var cancelled = DragArchiveSelection(session, "", choices, catalog, _ => handedOff = true);
            activeJob?.Cancel();
            await cancelled;
            record("a cancelled archive drag never hands files to the Shell", !handedOff &&
                (!Directory.Exists(work) || !Directory.EnumerateFileSystemEntries(work).Any()));
            await DragArchiveSelection(session, "", choices, catalog, data =>
            {
                record("archive drag publishes a real Shell file-drop object", ShellFileDrag.ContainsFiles(data));
                // Staging can change the layout. Aim at the row visible at handoff.
                var target = recipient.List;
                var folderItem = recipient.Entries.Single(entry => entry.FullPath == destination);
                target.ScrollIntoView(folderItem);
                WindowHost.UpdateLayout();
                if (target.ContainerFromItem(folderItem) is not FrameworkElement row || shellDrag == null)
                    throw new InvalidOperationException("Could not locate the archive drag target.");
                var point = row.TransformToVisual(WindowHost).TransformPoint(new(28, row.ActualHeight / 2));
                double scale = WindowHost.XamlRoot.RasterizationScale;
                shellDrag.DropForVerification(data, new(point.X * scale, point.Y * scale), move: false);
            });
            record("Shell archive drop copies the Unicode file and nested folder",
                File.ReadAllText(Path.Combine(destination, "один Ω.txt")) == "one" &&
                File.ReadAllText(Path.Combine(destination, "папка", "внутри.txt")) == "two");
            record("completed archive drag removes its staging and preserves the source session",
                source.ArchiveSession == session && File.Exists(zip) && !Directory.EnumerateFileSystemEntries(work).Any());
        }
        finally { archiveWorkFolder = new(); }
    }

    private async Task VerifyCloseDuringTransfer(string fixture, Action<string, bool> record)
    {
        await Navigate(fixture, remember: false);
        string source = Path.Combine(fixture, "close-during-copy.txt");
        string target = Directory.CreateDirectory(Path.Combine(fixture, "close-during-copy")).FullName;
        string existing = Path.Combine(target, Path.GetFileName(source));
        File.WriteAllText(source, "source");
        File.WriteAllText(existing, "destination");
        bool prompted = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) =>
        {
            if (promptDialog == null) return;
            timer.Stop();
            prompted = true;
            RequestClose();
        };
        Closed += (_, _) => record("closing during a filesystem overwrite prompt cancels the worker and preserves both files",
            prompted && operationCancelled && activeJob == null && !busy &&
            File.ReadAllText(source) == "source" && File.ReadAllText(existing) == "destination");
        timer.Start();
        try
        {
            await RunOperation("Проверка закрытия при копировании", job => FileSystemOperations.Transfer([source], target, false, job),
                showResult: false);
            if (!prompted) record("close test opens the real filesystem overwrite prompt", false);
        }
        finally { timer.Stop(); }
    }

    private async Task VerifyPanels(string output, string fixture, string source, string destination, Action<string, bool> record)
    {
        var left = panels[0];
        var right = panels[1];
        // The inner archive is a real PE member of a temporary TAR. Closing the
        // panel would release its temporary file and break the retained session.
        string containerPath = Path.Combine(fixture, "nested.tar");
        using (var tar = new System.Formats.Tar.TarWriter(File.Create(containerPath)))
            tar.WriteEntry(left.ArchiveSession!.RootPath, "inner.dll");
        await OpenArchive(containerPath, false);
        var outer = left.ArchiveSession!;
        await OpenNestedArchive(left.Entries.Single(e => e.Name == "inner.dll"));
        var leftArchive = left.ArchiveSession!;
        record("left pane opens an actual nested archive with its own temporary file",
            leftArchive.Parent == outer && File.Exists(leftArchive.PhysicalPath));
        await SetTwoPanels(true);
        await Task.Delay(150);
        record("two independently laid out lists with first-use filesystem path",
            twoPanels && right.Directory == Path.GetDirectoryName(leftArchive.RootPath) &&
            left.List.ActualWidth > 0 && right.List.ActualWidth > 0 &&
            left.List != right.List && left.ActiveLine.Visibility == Visibility.Visible);

        ActivatePanel(right);
        await Navigate(destination);
        await GoBack();
        record("right navigation and back leave the left archive open",
            right.Directory == Path.GetDirectoryName(leftArchive.RootPath) && right.History.Count == 0 &&
            left.ArchiveSession == leftArchive && !leftArchive.IsClosed);
        await OpenArchive(leftArchive.RootPath, true);
        var rightArchive = right.ArchiveSession;
        record("opening the same archive twice creates separate sessions",
            rightArchive != null && rightArchive.Identity != leftArchive.Identity && !leftArchive.IsClosed);

        await SetTwoPanels(false);
        record("single view keeps the active right pane and suspends left in place",
            right.ListHost.Visibility == Visibility.Visible && Grid.GetColumn(right.ListHost) == 0 &&
            left.ListHost.Visibility == Visibility.Collapsed && !leftArchive.IsClosed && right.ArchiveSession == rightArchive);
        await SetTwoPanels(true);
        record("reopening split retains both sessions and restores visual order",
            Grid.GetColumn(left.ListHost) == 0 && Grid.GetColumn(right.ListHost) == 2 &&
            left.ArchiveSession == leftArchive && leftArchive.Parent == outer && File.Exists(leftArchive.PhysicalPath) &&
            right.ArchiveSession == rightArchive && rightArchive is { IsClosed: false });

        await Navigate(destination);
        record("leaving one archive releases only its own session",
            rightArchive is { IsClosed: true } && !leftArchive.IsClosed && right.Directory == destination);
        view = "SmallIcons";
        right.Columns[0] = right.Columns[0] with { Width = 240 };
        BuildList();
        ActivatePanel(left);
        record("views and column widths are owned by each pane",
            left.View == "Details" && left.Columns[0].Width != right.Columns[0].Width && right.List is GridView);
        await Navigate(fixture);
        record("navigating away closes the owned nested chain and its temporary file",
            leftArchive.IsClosed && outer.IsClosed && !File.Exists(leftArchive.PhysicalPath));
        var row = left.Entries.Single(e => e.FullPath == source);
        left.List.SelectedItem = row;
        left.Current = row;
        FocusFileList();
        await Task.Delay(150);
        record("filesystem transfer defaults to the other pane's directory",
            activePanel == left && OtherFilesystemDirectory == destination && CopyToButton.IsEnabled);

        var result = await TransferFiles([source], OtherFilesystemDirectory, move: false);
        string copied = Path.Combine(destination, Path.GetFileName(source));
        record("copy updates both lists and keeps source selection",
            result?.Succeeded == true && File.ReadAllText(copied) == File.ReadAllText(source) &&
            right.Entries.Any(e => e.FullPath == copied) && left.List.SelectedItem is Models.FileEntry marked && marked.FullPath == source);
        ActivatePanel(right);
        right.List.SelectedItem = right.Entries.Single(e => e.FullPath == copied);
        await NavigateDirectory(left, Path.Combine(fixture, "move-destination"), remember: true);
        record("passive navigation preserves active right selection and commands",
            activePanel == right && right.List.SelectedItems.Count == 1 && CopyToButton.IsEnabled);
        string moved = Path.Combine(OtherFilesystemDirectory, "cross-panel");
        Directory.CreateDirectory(moved);
        await NavigateDirectory(left, moved, remember: true);
        result = await TransferFiles([copied], OtherFilesystemDirectory, move: true);
        record("move removes source from right and appears in left",
            result?.Succeeded == true && !File.Exists(copied) && right.Entries.All(e => e.FullPath != copied) &&
            left.Entries.Any(e => e.FullPath == Path.Combine(moved, Path.GetFileName(source))));

        var previousSize = AppWindow.Size;
        AppWindow.Resize(new((int)(546 * Root.XamlRoot.RasterizationScale), previousSize.Height));
        await Task.Delay(180);
        record("narrow window keeps both path fields and both list viewports usable",
            left.Address.ActualWidth > 64 && right.Address.ActualWidth > 64 &&
            left.List.ActualWidth > 220 && right.List.ActualWidth > 220);
        AppWindow.Resize(previousSize);
        await Task.Delay(180);
        await NavigateDirectory(right, fixture, remember: false);
        FocusFileList();
        right.View = "Details";
        BuildList(right);
        foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
        {
            WindowHost.RequestedTheme = theme;
            RefreshColors();
            await Task.Delay(100);
            ResizePanels(-100);
            ListBand.UpdateLayout();
            record($"split widths align across path, list and status in {theme}",
                left.ListHost.ActualWidth > 0 && right.ListHost.ActualWidth > left.ListHost.ActualWidth &&
                Math.Abs(left.Navigation.ActualWidth - left.ListHost.ActualWidth) < 1 &&
                Math.Abs(right.StatusHost.ActualWidth - right.ListHost.ActualWidth) < 1);
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(WindowHost);
            var pixels = await bitmap.GetPixelsAsync();
            using var file = File.Open(Path.Combine(output, $"{theme}-panels.png"), FileMode.Create);
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, file.AsRandomAccessStream());
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels.ToArray());
            await encoder.FlushAsync();
        }
    }
}
