using Arkvello.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Arkvello;

public sealed partial class MainWindow
{
    private async void OnRetarget(object sender, RoutedEventArgs e)
    {
        if (SingleFilesystemItem() is not { } item) return;
        configuring = true;
        try
        {
            var link = await Task.Run(() => FileLinks.Read(item.FullPath));
            if (closing) return;
            var target = new TextBox { Header = item.Name, Text = link.Target, MaxWidth = 480 };
            var dialog = NewDialog("Изменить цель ссылки", target, "Изменить", "Отмена");
            dialog.DefaultButton = ContentDialogButton.Close;
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || closing || target.Text == link.Target) return;
            string value = target.Text;
            await Task.Run(() => FileLinks.Retarget(item.FullPath, link.Kind, link.Target, value));
        }
        catch (Exception error) { ShowError(error.Message); return; }
        finally { configuring = false; if (closing) Close(); else FocusFileList(); }
        if (!closing) await ReloadFilesystem([item.FullPath]);
    }

    private async void OnFileLink(object sender, RoutedEventArgs e) => await ShowFileLink();

    private async Task ShowFileLink()
    {
        if (SingleFilesystemItem() is not { } item) return;
        var type = new ComboBox { Header = "Тип ссылки", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var (label, kind) in new[]
        {
            ("Жёсткая ссылка", FileLinkKind.Hard), ("Символическая ссылка на файл", FileLinkKind.SymbolicFile),
            ("Символическая ссылка на папку", FileLinkKind.SymbolicFolder), ("Точка соединения", FileLinkKind.Junction),
            ("Ссылка WSL", FileLinkKind.Wsl)
        }) type.Items.Add(new ComboBoxItem { Content = label, Tag = kind });
        type.SelectedIndex = item.IsDirectory ? 3 : 0;
        FileLinkKind Kind() => (FileLinkKind)((ComboBoxItem)type.SelectedItem).Tag;
        string destination = OtherFilesystemDirectory.Length > 0 ? OtherFilesystemDirectory : directory;
        string name = SameDirectory(destination, Path.GetDirectoryName(item.FullPath)!) ? item.Name + " - ссылка" : item.Name;
        var path = new TextBox { Header = "Путь новой ссылки", Text = Path.Combine(destination, name) };
        var target = new TextBox { Header = "Цель ссылки", Text = item.FullPath };
        var error = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Error };
        var fields = new StackPanel { Spacing = 8, MaxWidth = 520 };
        fields.Children.Add(type);
        fields.Children.Add(path);
        var pickTarget = AddSettingsPicker(target, async () =>
        {
            if (Kind() is FileLinkKind.SymbolicFolder or FileLinkKind.Junction) return await PickFolder();
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add("*");
            InitSettingsPicker(picker);
            return (await picker.PickSingleFileAsync())?.Path;
        }, error);
        type.SelectionChanged += (_, _) => ((Button)pickTarget.Children[1]).IsEnabled = Kind() != FileLinkKind.Wsl;
        fields.Children.Add(pickTarget);
        fields.Children.Add(error);
        var dialog = NewDialog("Создать ссылку", fields, "Создать", "Отмена");
        string? output = null;
        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (string.IsNullOrWhiteSpace(path.Text))
            {
                error.Message = "Введите путь новой ссылки.";
                error.IsOpen = true;
                args.Cancel = true;
                return;
            }
            try { output = Path.GetFullPath(path.Text.Trim(), directory); }
            catch (Exception failure)
            {
                error.Message = failure.Message;
                error.IsOpen = true;
                args.Cancel = true;
            }
        };
        configuring = true;
        UpdateStatus();
        ContentDialogResult choice;
        try { choice = await dialog.ShowAsync(); }
        finally { configuring = false; UpdateStatus(); }
        if (closing) { Close(); return; }
        if (choice != ContentDialogResult.Primary || output == null) { FocusFileList(); return; }
        var linkKind = Kind();
        string targetPath = target.Text.Trim();
        var result = await RunOperation("Создание ссылки", job =>
        {
            job.ThrowIfCancellationRequested();
            FileLinks.Create(output, targetPath, linkKind);
            return new(0, job.Issues);
        }, showSuccess: false, delayProgress: true);
        if (closing || result?.Succeeded != true) return;
        var parent = Path.GetDirectoryName(output)!;
        if (SameDirectory(directory, parent)) await ReloadFilesystem([output]);
        else if (OtherFilesystemDirectory.Length > 0 && SameDirectory(parent, OtherFilesystemDirectory))
            await NavigateDirectory(OtherPanel, OtherFilesystemDirectory, remember: false, refresh: true);
    }
}
