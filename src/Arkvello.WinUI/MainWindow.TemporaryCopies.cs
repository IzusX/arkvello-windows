using System.Diagnostics;
using Arkvello.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Arkvello;

public sealed partial class MainWindow
{
    private async void OnTemporaryCopies(object sender, RoutedEventArgs e)
    {
        if (CopyCatalog is { } catalog) await ShowTemporaryCopies(catalog);
    }

    private async Task ShowTemporaryCopies(TemporaryCopies catalog)
    {
        if (!SelectionReady || currentDialog != null) return;
        try
        {
            while (!closing)
            {
                TemporaryCopy[] copies = [];
                var loaded = await RunOperation("Поиск временных копий", job =>
                {
                    copies = catalog.Read(job);
                    return new(0, job.Issues);
                }, showSuccess: false, delayProgress: true);
                if (closing || loaded?.Succeeded != true) return;

                var items = new ListView { ItemsSource = copies, SelectionMode = ListViewSelectionMode.Single, MaxHeight = 220 };
                AutomationProperties.SetName(items, "Список временных копий");
                var details = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, MaxLines = 6 };
                var reveal = new Button { Content = "Открыть папку", IsEnabled = false };
                var remove = new Button { Content = "Удалить…", IsEnabled = false };
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                actions.Children.Add(reveal);
                actions.Children.Add(remove);
                var body = new StackPanel { Spacing = 8, MaxWidth = 540 };
                if (copies.Length == 0) body.Children.Add(new TextBlock { Text = "Сохранённых временных копий нет." });
                else
                {
                    body.Children.Add(items);
                    body.Children.Add(details);
                    body.Children.Add(actions);
                }
                var dialog = NewDialog("Временные копии", body, close: "Закрыть");
                TemporaryCopy? requested = null;
                reveal.Click += (_, _) =>
                {
                    if (items.SelectedItem is not TemporaryCopy item) return;
                    try
                    {
                        if (!Directory.Exists(item.Folder)) throw new DirectoryNotFoundException(item.Folder);
                        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
                            { UseShellExecute = false };
                        start.ArgumentList.Add(item.Folder);
                        using var process = Process.Start(start);
                    }
                    catch (Exception error) { details.Text = error.Message; }
                };
                remove.Click += (_, _) => { requested = items.SelectedItem as TemporaryCopy; dialog.Hide(); };
                items.SelectionChanged += (_, _) =>
                {
                    reveal.IsEnabled = remove.IsEnabled = items.SelectedItem is TemporaryCopy;
                    details.Text = items.SelectedItem is TemporaryCopy item ? item.Source + "\n" + item.Path : "";
                };
                if (copies.Length > 0) items.SelectedIndex = 0;
                configuring = true;
                UpdateStatus();
                try
                {
                    await dialog.ShowAsync();
                    if (closing || requested == null) return;
                    var message = new TextBlock
                    {
                        Text = requested.Name + "\n\nЗакройте копию во внешней программе. Удаление необратимо.",
                        TextWrapping = TextWrapping.Wrap
                    };
                    var confirm = NewDialog("Удалить временную копию?", message, "Удалить", "Отмена");
                    confirm.DefaultButton = ContentDialogButton.Close;
                    if (await confirm.ShowAsync() != ContentDialogResult.Primary) continue;
                    if (!closing && await ClipboardUsesCopy(requested))
                    {
                        ShowError("Эти файлы ещё в буфере обмена. Замените содержимое буфера перед удалением.");
                        return;
                    }
                }
                finally { configuring = false; UpdateStatus(); }
                if (closing) return;
                var deleted = await RunOperation("Удаление временной копии", job =>
                {
                    job.ThrowIfCancellationRequested();
                    catalog.Delete(requested);
                    return new(0, job.Issues);
                }, showSuccess: false, delayProgress: true);
                if (deleted?.Succeeded != true) return;
            }
        }
        catch (Exception error) { if (!closing) ShowError(error.Message); }
        finally
        {
            if (closing) Close();
            else FocusFileList();
        }
    }
}
