using Arkvello.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Arkvello;

public sealed partial class MainWindow
{
    private enum StreamAction { Close, Create, Export, Rename, Delete }

    private async void OnAlternateStreams(object sender, RoutedEventArgs e) => await ShowAlternateStreams();

    private async Task ShowAlternateStreams()
    {
        if (SingleFilesystemItem() is not { } item) return;
        try
        {
            while (!closing)
            {
                AlternateStream[] streams = [];
                var result = await RunOperation("Чтение потоков NTFS", job =>
                {
                    streams = AlternateStreams.Read(item.FullPath, job);
                    return new(0, job.Issues);
                }, showSuccess: false, delayProgress: true);
                if (closing || result?.Succeeded != true) return;

                var streamList = new ListView { ItemsSource = streams, SelectionMode = ListViewSelectionMode.Single, MaxHeight = 260 };
                var buttons = new Microsoft.UI.Xaml.Controls.VariableSizedWrapGrid { Orientation = Orientation.Horizontal };
                var body = new StackPanel { Spacing = 12, MinWidth = 360, MaxWidth = 520 };
                body.Children.Add(new TextBlock { Text = item.FullPath, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
                if (streams.Length == 0) body.Children.Add(new TextBlock { Text = "Именованных потоков нет." });
                else body.Children.Add(streamList);
                body.Children.Add(buttons);
                var dialog = NewDialog("Потоки NTFS", body, close: "Закрыть");
                StreamAction action = StreamAction.Close;
                Button AddAction(string label, StreamAction value, bool enabled)
                {
                    var button = new Button { Content = label, IsEnabled = enabled, Margin = new(0, 0, 8, 8) };
                    button.Click += (_, _) => { action = value; dialog.Hide(); };
                    buttons.Children.Add(button);
                    return button;
                }
                AddAction("Создать…", StreamAction.Create, true);
                var export = AddAction("Сохранить как…", StreamAction.Export, false);
                var rename = AddAction("Переименовать…", StreamAction.Rename, false);
                var delete = AddAction("Удалить…", StreamAction.Delete, false);
                streamList.SelectionChanged += (_, _) => export.IsEnabled = rename.IsEnabled = delete.IsEnabled = streamList.SelectedItem != null;
                await ShowStreamDialog(dialog);
                if (closing || action == StreamAction.Close) return;
                await RunStreamAction(item.FullPath, action, streamList.SelectedItem as AlternateStream);
            }
        }
        finally
        {
            if (closing) Close();
            else FocusFileList();
        }
    }

    private async Task RunStreamAction(string file, StreamAction action, AlternateStream? selected)
    {
        if (action == StreamAction.Create)
        {
            var name = new TextBox { Header = "Имя потока" };
            var content = new TextBox { Header = "Заполнить из файла", PlaceholderText = "Пустой поток" };
            var error = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Error };
            var fields = new StackPanel { Spacing = 8 };
            fields.Children.Add(name);
            fields.Children.Add(AddSettingsPicker(content, async () =>
            {
                var picker = new FileOpenPicker();
                picker.FileTypeFilter.Add("*");
                InitSettingsPicker(picker);
                return (await picker.PickSingleFileAsync())?.Path;
            }, error));
            fields.Children.Add(error);
            var dialog = NewDialog("Создать поток", fields, "Создать", "Отмена");
            if (await ShowStreamDialog(dialog) != ContentDialogResult.Primary || closing) return;
            string streamName = name.Text.Trim();
            string contentPath = content.Text.Trim();
            string parent = directory;
            await RunOperation("Создание потока", job =>
            {
                AlternateStreams.Create(file, streamName, contentPath.Length == 0 ? null : Path.GetFullPath(contentPath, parent), job);
                return new(0, job.Issues);
            }, showSuccess: false, delayProgress: true);
            return;
        }
        if (selected == null) return;
        if (action == StreamAction.Rename)
        {
            var name = new TextBox { Header = "Новое имя потока", Text = selected.Name };
            if (await ShowStreamDialog(NewDialog("Переименовать поток", name, "Переименовать", "Отмена")) != ContentDialogResult.Primary || closing) return;
            string requested = name.Text.Trim();
            if (requested == selected.Name) return;
            await RunOperation("Переименование потока", job =>
            {
                job.ThrowIfCancellationRequested();
                AlternateStreams.Rename(file, selected.Name, requested);
                return new(0, job.Issues);
            }, showSuccess: false, delayProgress: true);
            return;
        }
        if (action == StreamAction.Delete)
        {
            var dialog = NewDialog("Удалить поток?", new TextBlock { Text = selected.Name }, "Удалить", "Отмена");
            dialog.DefaultButton = ContentDialogButton.Close;
            if (await ShowStreamDialog(dialog) != ContentDialogResult.Primary || closing) return;
            await RunOperation("Удаление потока", job =>
            {
                job.ThrowIfCancellationRequested();
                AlternateStreams.Delete(file, selected.Name);
                return new(0, job.Issues);
            }, showSuccess: false, delayProgress: true);
            return;
        }

        var target = new TextBox { Header = "Путь файла назначения", Text = Path.Combine(directory, selected.Name) };
        var save = NewDialog("Сохранить поток", target, "Сохранить", "Отмена");
        if (await ShowStreamDialog(save) != ContentDialogResult.Primary || closing) return;
        string destination = target.Text.Trim();
        string basePath = directory;
        await RunOperation("Сохранение потока", job =>
        {
            string path = Path.GetFullPath(destination, basePath);
            AlternateStreams.Export(file, selected.Name, path, job);
            return new(0, job.Issues);
        }, showSuccess: false, delayProgress: true);
    }

    private async Task<ContentDialogResult> ShowStreamDialog(ContentDialog dialog)
    {
        configuring = true;
        UpdateStatus();
        try { return await dialog.ShowAsync(); }
        finally { configuring = false; UpdateStatus(); }
    }
}
