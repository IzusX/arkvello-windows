using Arkvello.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace Arkvello;

public sealed partial class MainWindow
{
    private bool CanCalculateHashes => SelectionReady && (FilesystemReady || archiveSession != null) &&
        (list.SelectedItems.Count > 0 || CurrentItem() != null);

    private async void OnCreateChecksumFile(object sender, RoutedEventArgs e) => await CreateChecksumFile();
    private async void OnVerifyChecksumFile(object sender, RoutedEventArgs e) => await VerifyChecksumFile();

    private async Task CreateChecksumFile()
    {
        if (!FilesystemReady) return;
        var files = OperatedFiles();
        if (files.Length == 0) return;
        string folder = directory;
        var name = new TextBox
        {
            Header = "Имя файла в текущей папке",
            Text = (files.Length == 1 ? files[0].Name : "checksums") + ".sha256"
        };
        var error = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Error };
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(name);
        body.Children.Add(error);
        var dialog = NewDialog("Создать файл SHA-256", body, "Создать", "Отмена");
        string destination = "";
        dialog.PrimaryButtonClick += (_, args) =>
        {
            try
            {
                string leaf = FileSystemOperations.ValidateName(name.Text.Trim());
                if (!leaf.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase)) leaf += ".sha256";
                destination = Path.Combine(folder, leaf);
                if (File.Exists(destination) || Directory.Exists(destination))
                    throw new IOException("Файл с таким именем уже существует.");
            }
            catch (Exception failure) when (failure is ArgumentException or IOException)
            {
                error.Message = failure.Message;
                error.IsOpen = true;
                args.Cancel = true;
            }
        };
        configuring = true;
        UpdateStatus();
        try { if (await dialog.ShowAsync() != ContentDialogResult.Primary || closing) return; }
        finally
        {
            configuring = false;
            UpdateStatus();
            if (closing) Close();
            else FocusFileList();
        }
        var result = await RunOperation("Создание файла SHA-256",
            job => ChecksumFiles.Create(destination, files.Select(file => file.FullPath).ToArray(), job),
            delayProgress: true, cancellationMessage: "Создание файла контрольных сумм отменено.");
        if (!closing && result?.Succeeded == true) await ReloadFilesystem([destination]);
    }

    private async Task VerifyChecksumFile()
    {
        if (FileForVolumes() is not { } file) return;
        await RunOperation("Проверка файла контрольных сумм", job => ChecksumFiles.Verify(file.FullPath, job),
            delayProgress: true, cancellationMessage: "Проверка контрольных сумм остановлена.");
    }

    private void PopulateHashMenu(MenuFlyoutSubItem menu)
    {
        foreach (var (label, method) in new (string, string)[]
        {
            ("CRC-32", "CRC32"), ("CRC-64", "CRC64"), ("XXH64", "XXH64"), ("MD5", "MD5"),
            ("SHA-1", "SHA1"), ("SHA-256", "SHA256"), ("SHA-384", "SHA384"), ("SHA-512", "SHA512"),
            ("SHA3-256", "SHA3-256"), ("BLAKE2sp", "BLAKE2sp"), ("Все алгоритмы", "*")
        })
        {
            var item = new MenuFlyoutItem { Text = label };
            item.Click += async (_, _) => await ShowHashes(method);
            menu.Items.Add(item);
        }
    }

    private async Task ShowHashes(string method)
    {
        if (!CanCalculateHashes) return;
        var files = OperatedFiles();
        var session = archiveSession;
        string[] paths = session == null ? files.Select(item => item.FullPath).ToArray() : [];
        uint[] indices = session == null ? [] : ArchiveIndices(files);
        if (session != null && indices.Length == 0) return;
        string folder = directory;
        FileHashSummary? summary = null;
        var result = await RunOperation("Расчёт контрольных сумм", job =>
        {
            var calculated = session == null ? FileSystemOperations.CalculateHashes(folder, paths, method, job)
                : session.Archive.CalculateHashes(indices, method, job);
            summary = calculated.Summary;
            return calculated.Result;
        }, showSuccess: false, delayProgress: true, cancellationMessage: "Расчёт контрольных сумм остановлен.");
        if (closing || result?.Succeeded != true || summary == null) return;

        await ShowHashSummary(summary);
    }

    private async Task ShowHashSummary(FileHashSummary summary)
    {
        bool singleFile = summary.Files == 1 && summary.Folders == 0;
        var lines = new List<string>
        {
            singleFile ? summary.FirstFile : $"Файлов: {summary.Files:N0} · Папок: {summary.Folders:N0}",
            $"Размер: {summary.Bytes:N0} Б"
        };
        foreach (var digest in summary.Digests)
        {
            lines.Add("");
            lines.Add(singleFile ? $"{digest.Method}: {digest.Data}" : $"{digest.Method} (данные): {digest.Data}");
            if (!singleFile) lines.Add($"{digest.Method} (данные и имена): {digest.DataAndNames}");
        }
        var values = new TextBox
        {
            AcceptsReturn = true, Text = string.Join(Environment.NewLine, lines), IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap, MaxHeight = 360, MaxWidth = 480
        };
        AutomationProperties.SetName(values, "Результаты расчёта контрольных сумм");
        ScrollViewer.SetVerticalScrollBarVisibility(values, ScrollBarVisibility.Auto);
        var dialog = NewDialog("Контрольные суммы", values, "Копировать", "Закрыть");
        dialog.DefaultButton = ContentDialogButton.Close;
        configuring = true;
        ContentDialogResult choice;
        try { choice = await dialog.ShowAsync(); }
        finally { configuring = false; }
        if (closing) return;
        if (choice == ContentDialogResult.Primary)
        {
            try
            {
                var package = new DataPackage();
                package.SetText(values.Text);
                Clipboard.SetContent(package);
                Clipboard.Flush();
            }
            catch (Exception error) { ShowError(error.Message); }
        }
        FocusFileList();
    }
}
