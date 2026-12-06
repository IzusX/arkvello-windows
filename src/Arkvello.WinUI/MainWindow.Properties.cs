using Arkvello.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Arkvello;

public sealed partial class MainWindow
{
    private bool CanShowProperties => SelectionReady && (archiveSession != null ||
        (activePanel.DirectoryAvailable && (list.SelectedItems.Count != 0 || CurrentItem() != null)));

    private async void OnProperties(object sender, RoutedEventArgs e) => await ShowProperties();

    private async Task ShowProperties()
    {
        if (!CanShowProperties) return;
        var selected = OperatedFiles();
        if (archiveSession is not { } session)
        {
            try { ShellFileDrag.ShowProperties(directory, selected.Select(item => item.FullPath).ToArray()); }
            catch (Exception error) { ShowError(error.Message); }
            return;
        }

        var contents = new List<(string Title, IReadOnlyList<(string Name, string Value)> Rows)>();
        string location = Location;
        string prefix = archivePrefix;
        var result = await RunOperation("Чтение свойств", job =>
        {
            var selection = new List<(string, string)> { ("Путь", location) };
            if (selected.Length == 1) selection.Add(("Имя", selected[0].Name));
            if (selected.Length > 1) selection.Add(("Выбрано элементов", selected.Length.ToString("N0")));

            var single = selected.Length == 1 ? selected[0] : null;
            uint? itemIndex = single?.ArchiveIndex;
            if (single is { IsDirectory: true })
            {
                string path = single.FullPath.TrimEnd('/');
                itemIndex = session.Entries.FirstOrDefault(e => e.IsDirectory &&
                    e.Path.Replace('\\', '/').TrimEnd('/') == path)?.Index;
            }
            if (itemIndex is uint index)
            {
                var member = session.Archive.ReadDetails(job, index);
                if (!member.Result.Succeeded) return member.Result;
                selection.AddRange(member.Values.Select(DetailRow));
            }
            if (single?.IsDirectory != false)
            {
                var indices = selected.SelectMany(item => item.DescendantIndices ??
                    (item.ArchiveIndex is uint id ? [id] : Array.Empty<uint>())).ToHashSet();
                var folders = new HashSet<string>(StringComparer.Ordinal);
                int files = 0;
                decimal size = 0, packed = 0;
                foreach (var item in session.Entries)
                {
                    job.ThrowIfCancellationRequested();
                    string path = item.Path.Replace('\\', '/').TrimEnd('/');
                    if (selected.Length == 0 ? !path.StartsWith(prefix, StringComparison.Ordinal) : !indices.Contains(item.Index)) continue;
                    if (item.IsDirectory) folders.Add(path);
                    else
                    {
                        files++;
                        size += item.Size.GetValueOrDefault();
                    }
                    packed += item.PackedSize;
                    for (int separator = path.LastIndexOf('/'); separator >= prefix.Length; separator = path.LastIndexOf('/', separator - 1))
                    {
                        if (!folders.Add(path[..separator]) || separator == 0) break;
                    }
                }
                selection.Add(("Папок", folders.Count.ToString("N0")));
                selection.Add(("Файлов", files.ToString("N0")));
                selection.Add(("Размер файлов", size.ToString("N0") + " Б"));
                selection.Add(("Сжатый размер", packed.ToString("N0") + " Б"));
            }
            contents.Add((selected.Length == 0 ? "Текущая папка" : "Выбранные элементы", selection));
            for (ArchiveSession? level = session; level != null; level = level.Parent)
            {
                var metadata = level.Archive.ReadDetails(job);
                if (!metadata.Result.Succeeded) return metadata.Result;
                string physicalPath = level.PhysicalPath;
                string displayPath = level.DisplayPath;
                string title = level == session ? "Открытый архив" : "Родительский архив";
                foreach (var group in metadata.Values.GroupBy(detail => detail.Level))
                    contents.Add((group.Key == 0 ? title : $"{title} · уровень {group.Key + 1}",
                        group.Select(detail => DetailRow(detail.Column.Id == 3 && detail.Value == physicalPath
                            ? detail with { Value = displayPath } : detail)).ToArray()));
            }
            return new(0, job.Issues);
        }, showSuccess: false, delayProgress: true);
        if (closing || result?.Succeeded != true) return;

        var body = new StackPanel { Spacing = 16, MaxWidth = 460 };
        foreach (var section in contents)
        {
            var rows = new StackPanel { Spacing = 6 };
            var heading = new TextBlock { Text = section.Title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
            rows.Children.Add(heading);
            foreach (var (name, value) in section.Rows)
            {
                var row = new TextBlock { Text = name + " · " + value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
                rows.Children.Add(row);
            }
            body.Children.Add(rows);
        }
        var scroll = new ScrollViewer { MaxHeight = 440, Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        configuring = true;
        try { await NewDialog("Свойства", scroll, close: "Закрыть").ShowAsync(); }
        finally { configuring = false; }
        if (!closing) FocusFileList();
    }

    private static (string Name, string Value) DetailRow(ArchiveDetail detail) => (PropertyLabel(detail.Column),
        detail.Column.Type == 11 ? (detail.Value == "+" ? "Да" : detail.Value == "-" ? "Нет" : detail.Value) : detail.Value);
}
