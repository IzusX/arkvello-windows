using Arkvello.Models;
using Arkvello.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Arkvello;

public sealed partial class MainWindow
{
    private FileEntry? SingleFilesystemItem() => !FilesystemReady ? null :
        list.SelectedItems.Count switch
        {
            0 => CurrentItem(),
            1 => list.SelectedItems[0] as FileEntry,
            _ => null
        };

    private FileEntry? FileForVolumes() => SingleFilesystemItem() is { IsDirectory: false } item ? item : null;

    private async void OnSplitFile(object sender, RoutedEventArgs e) => await RunFileVolumes(split: true);
    private async void OnCombineFile(object sender, RoutedEventArgs e) => await RunFileVolumes(split: false);

    private async Task RunFileVolumes(bool split)
    {
        if (FileForVolumes() is not { } item) return;
        VolumeSet? sequence = null;
        if (!split)
        {
            var scanned = await RunOperation("Поиск частей файла", job =>
            {
                sequence = FileVolumes.FindParts(item.FullPath, job);
                return new(0, job.Issues);
            }, showSuccess: false, delayProgress: true);
            if (closing || scanned?.Succeeded != true || sequence == null) return;
        }

        string title = split ? "Разбить файл" : "Объединить части";
        string suggested = OtherFilesystemDirectory.Length > 0 ? OtherFilesystemDirectory : directory;
        var target = new TextBox { Header = "Папка назначения", Text = suggested };
        var size = new TextBox { Header = "Размер частей", Text = "10M", PlaceholderText = "Например, 500K 10M" };
        var error = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Error };
        var content = new StackPanel { Spacing = 12, MaxWidth = 520 };
        content.Children.Add(new TextBlock
        {
            Text = sequence == null ? item.Name : $"{sequence.OutputName}\n{sequence.Parts.Length:N0} частей · {sequence.Bytes:N0} Б\n{Path.GetFileName(sequence.Parts[0])} … {Path.GetFileName(sequence.Parts[^1])}",
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(AddSettingsPicker(target, PickFolder, error));
        if (split) content.Children.Add(size);
        content.Children.Add(error);
        var dialog = NewDialog(title, content, split ? "Разбить" : "Объединить", "Отмена");
        string destination = "";
        ulong[] sizes = [];
        int count = 0;
        dialog.PrimaryButtonClick += (_, args) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(target.Text)) throw new FormatException("Укажите папку назначения.");
                destination = Path.GetFullPath(target.Text.Trim(), directory);
                if (split)
                {
                    sizes = size.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(ParseArchiveSize).ToArray();
                    count = FileVolumes.Count((ulong)new FileInfo(item.FullPath).Length, sizes);
                    if (count < 2) throw new FormatException("Размер первой части должен быть меньше размера файла.");
                }
            }
            catch (Exception failure)
            {
                error.Message = failure.Message;
                error.IsOpen = true;
                args.Cancel = true;
            }
        };
        configuring = true;
        UpdateStatus();
        try
        {
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || closing) return;
            if (count >= 100)
            {
                var confirmation = NewDialog("Подтвердите разбиение",
                    new TextBlock { Text = $"Будет создано {count:N0} частей." }, "Разбить", "Отмена");
                confirmation.DefaultButton = ContentDialogButton.Close;
                if (await confirmation.ShowAsync() != ContentDialogResult.Primary || closing) return;
            }
        }
        finally
        {
            configuring = false;
            UpdateStatus();
            if (closing) Close();
            else FocusFileList();
        }

        var result = await RunOperation(title, job => split
            ? FileVolumes.Split(item.FullPath, destination, sizes, count, job)
            : FileVolumes.Combine(sequence!, destination, job), delayProgress: true,
            cancellationMessage: "Операция отменена. Исходные файлы сохранены.");
        if (closing || result?.Succeeded != true) return;
        string firstOutput = Path.Combine(destination, sequence?.OutputName ??
            FileVolumes.PartName(item.Name, 1, count));
        if (SameDirectory(directory, destination)) await ReloadFilesystem([firstOutput]);
        else if (OtherFilesystemDirectory.Length > 0 && SameDirectory(OtherFilesystemDirectory, destination))
            await NavigateDirectory(OtherPanel, OtherFilesystemDirectory, remember: false, refresh: true);
    }

    private async Task<string?> PickFolder()
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitSettingsPicker(picker);
        return (await picker.PickSingleFolderAsync())?.Path;
    }
}
