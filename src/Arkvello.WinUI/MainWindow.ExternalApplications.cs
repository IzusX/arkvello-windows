using System.Diagnostics;
using Arkvello.Models;
using Arkvello.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Arkvello;

public sealed partial class MainWindow
{
    private bool CanLaunchItem(FileEntry? item) =>
        item is { IsDirectory: false } && (archiveSession == null ? FilesystemReady : item.ArchiveIndex.HasValue);

    private async void OnViewFile(object sender, RoutedEventArgs e) => await ViewCurrent();

    private static void LaunchExternal(string command, params string[] files)
    {
        ExternalApplication application;
        if (string.IsNullOrWhiteSpace(command))
            application = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe"), "");
        else if (ExternalApplication.TryParse(command, out var configured))
            application = configured!;
        else throw new IOException("Проверьте путь к внешней программе в настройках.");
        using var process = Process.Start(application.CreateStartInfo(files));
    }

    private async void OnOpenOutside(object sender, RoutedEventArgs e)
    {
        if (CurrentItem() is { } item) await OpenOutside(item);
    }

    private async Task OpenOutside(FileEntry item)
    {
        if (!SelectionReady || !CanLaunchItem(item)) return;
        if (archiveSession != null)
        {
            configuring = true;
            try
            {
                var dialog = NewDialog("Открыть во внешней программе?", new TextBlock
                {
                    Text = item.FullPath + "\n\nWindows откроет временную копию. Открывайте файлы только из доверенных архивов. Для сохранения изменений в архиве используйте F4.",
                    TextWrapping = TextWrapping.Wrap, MaxWidth = 460
                }, "Открыть", "Отмена");
                dialog.DefaultButton = ContentDialogButton.Close;
                if (await dialog.ShowAsync() != ContentDialogResult.Primary || closing) return;
            }
            finally { configuring = false; }
        }
        await ViewFile(item, system: true);
    }

    private async Task ViewCurrent()
    {
        if (SelectionReady && CurrentItem() is { } item && CanLaunchItem(item)) await ViewFile(item, system: false);
    }

    private async Task ViewFile(FileEntry item, bool system)
    {
        void Launch(string path)
        {
            if (system)
            {
                using var app = Process.Start(new ProcessStartInfo(path)
                {
                    UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path)!
                });
            }
            else LaunchExternal(viewerCommand, path);
        }
        if (archiveSession is not { } session)
        {
            try { Launch(item.FullPath); }
            catch (Exception error) { ShowError(error.Message); }
            return;
        }

        ArchiveTemporaryFile? output = null;
        IDisposable? tracking = null;
        bool preserve = false;
        try
        {
            var result = await RunOperation("Подготовка к просмотру", job =>
            {
                output = new(item.Name, archiveWorkFolder.Resolve(session.RootPath));
                return session.Archive.ExportItem(item.ArchiveIndex!.Value, output.Path, job);
            }, showSuccess: false, delayProgress: true);
            if (closing || result?.Succeeded != true || output == null) return;
            tracking = CopyCatalog?.Track(output, item.Name, session.RootPath, recovery: false);
            Launch(output.Path);
            preserve = true;
            var body = new TextBlock
            {
                Text = item.Name + "\n\nЗакройте файл в программе просмотра перед удалением временной копии.\n\n" + output.Path,
                MaxWidth = 480,
                TextWrapping = TextWrapping.Wrap
            };
            configuring = true;
            UpdateStatus();
            try
            {
                var answer = await NewDialog("Просмотр файла", body, "Удалить копию", "Оставить копию").ShowAsync();
                preserve = answer != ContentDialogResult.Primary;
            }
            finally { configuring = false; UpdateStatus(); }
        }
        catch (Exception error) { ShowError(error.Message); }
        finally
        {
            if (!preserve) output?.Dispose();
            tracking?.Dispose();
            if (closing) Close();
            else FocusFileList();
        }
    }

    private string[]? ComparePaths()
    {
        if (!FilesystemReady) return null;
        var files = list.SelectedItems;
        if (files.Count == 2 && files[0] is FileEntry { IsDirectory: false } left &&
            files[1] is FileEntry { IsDirectory: false } right)
            return [left.FullPath, right.FullPath];
        string otherDirectory = OtherFilesystemDirectory;
        if (otherDirectory.Length == 0 || FileForVolumes() is not { } first) return null;

        var otherSelection = OtherPanel.List.SelectedItems;
        if (otherSelection.Count == 1 && otherSelection[0] is FileEntry second)
            return second.IsDirectory ? null : [first.FullPath, second.FullPath];
        return [first.FullPath, Path.Combine(otherDirectory, first.Name)];
    }

    private void OnCompare(object sender, RoutedEventArgs e)
    {
        if (ComparePaths() is not { } paths) return;
        if (string.IsNullOrWhiteSpace(diffCommand))
        {
            ShowError("Укажите программу сравнения в настройках.");
            return;
        }
        try { LaunchExternal(diffCommand, paths); }
        catch (Exception error) { ShowError(error.Message); }
    }
}
