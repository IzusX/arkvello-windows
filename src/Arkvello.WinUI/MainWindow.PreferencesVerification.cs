using System.Text.Json;
using Arkvello.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace Arkvello;

public sealed partial class MainWindow
{
    private async Task VerifyWindowPreferences(string output, string mode)
    {
        var checks = new List<object>();
        void Check(string name, bool passed)
        {
            checks.Add(new { name, passed });
            if (!passed) Environment.ExitCode = 1;
        }
        static IEnumerable<T> Controls<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (var nested in Controls<T>(child)) yield return nested;
            }
        }
        async Task<ContentDialog> SettingsDialog()
        {
            for (int i = 0; i < 80; i++)
            {
                if (currentDialog is { ActualHeight: > 0 } dialog && Equals(dialog.Title, "Настройки")) return dialog;
                await Task.Delay(25);
            }
            throw new InvalidOperationException("Settings dialog did not open.");
        }
        static void Press(ContentDialog dialog, string label)
        {
            var button = Controls<Button>(dialog).Single(control => Equals(control.Content, label));
            ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(button).GetPattern(PatternInterface.Invoke)).Invoke();
        }

        try
        {
            var left = panels[0];
            var right = panels[1];
            if (mode is "write" or "corrupt")
            {
                Check($"{mode} settings start with the standard theme, view and panel count",
                    WindowHost.RequestedTheme == ElementTheme.Default && !twoPanels && left.View == "Details" &&
                    left.Columns[0] == new Column("Имя", "Name", 420) && splitRatio == .5);
                Check($"{mode} settings default to empty histories and enabled auto-refresh",
                    recentPaths.Count == 0 && transferDestinations.Count == 0 && extractDestinations.Count == 0 && autoRefresh);
                Check($"{mode} settings default to an empty favorites menu and standard list options",
                    favorites.All(location => location == null) && realFileIcons && !gridLines &&
                    scalePercent == 100 && extractionMemoryLimit == ulong.MaxValue);
            }
            if (mode == "write")
            {
                var settings = ShowSettings();
                var dialog = await SettingsDialog();
                var memory = Controls<TextBox>(dialog).Single(field => Equals(field.Header, "Предел памяти распаковки, МиБ"));
                memory.Text = "invalid";
                Press(dialog, "Применить");
                await Task.Delay(100);
                Check("invalid memory limit keeps the dialog open and changes no settings",
                    currentDialog == dialog && extractionMemoryLimit == ulong.MaxValue &&
                    Controls<InfoBar>(dialog).Any(message => message.IsOpen));
                Controls<CheckBox>(dialog).Single(field => Equals(field.Content, "Значки файлов из Проводника")).IsChecked = false;
                Press(dialog, "Отмена");
                await settings;
                Check("cancelling settings discards edits", realFileIcons && !gridLines && extractionMemoryLimit == ulong.MaxValue);

                settings = ShowSettings();
                dialog = await SettingsDialog();
                var modeField = Controls<ComboBox>(dialog).Single(field => Equals(field.Header, "Рабочая папка"));
                modeField.SelectedItem = modeField.Items.Cast<ComboBoxItem>().Single(item => Equals(item.Tag, WorkFolderMode.Custom));
                await Task.Delay(50);
                var folder = Controls<TextBox>(dialog).Single(field => Equals(field.Header, "Путь к рабочей папке"));
                folder.Text = "relative";
                Press(dialog, "Применить");
                await Task.Delay(100);
                Check("relative work-folder path is rejected without saving",
                    currentDialog == dialog && archiveWorkFolder.Mode == WorkFolderMode.System);
                folder.Text = Path.Combine(output, "Работа с архивами");
                var editor = Controls<TextBox>(dialog).Single(field => Equals(field.Header, "Редактор (F4)"));
                editor.Text = "relative.exe";
                Press(dialog, "Применить");
                await Task.Delay(100);
                Check("invalid external command is rejected without saving", currentDialog == dialog && editorCommand.Length == 0);
                editor.Text = TestExternalCommand(output);
                Controls<CheckBox>(dialog).Single(field => Equals(field.Content, "Значки файлов из Проводника")).IsChecked = false;
                Controls<CheckBox>(dialog).Single(field => Equals(field.Content, "Линии сетки в таблице")).IsChecked = true;
                foreach (string option in new[] { "Открывать одним щелчком", "Панель команд", "Строка состояния" })
                    Controls<CheckBox>(dialog).Single(field => Equals(field.Content, option)).IsChecked = option.StartsWith("Открывать");
                var scale = Controls<ComboBox>(dialog).Single(field => Equals(field.Header, "Масштаб основного окна"));
                scale.SelectedItem = scale.Items.Cast<ComboBoxItem>().Single(item => Equals(item.Tag, 90));
                Controls<TextBox>(dialog).Single(field => Equals(field.Header, "Предел памяти распаковки, МиБ")).Text = "2048";
                Press(dialog, "Применить");
                await settings;
                Check("applying settings updates both file-list rendering and the extraction limit",
                    !realFileIcons && gridLines && scalePercent == 90 && left.RefreshIcons == null &&
                    extractionMemoryLimit == 2048 * BytesPerMiB);
                Check("applying settings uses the custom work folder and the executable with arguments",
                    archiveWorkFolder.Resolve(Path.Combine(output, "source.7z")) == folder.Text &&
                    editorCommand == TestExternalCommand(output));

                OnTheme(ThemeMenu.Items[2], new RoutedEventArgs());
                await SetTwoPanels(true);
                ResizePanels((ListBand.ActualWidth - 8) * .13);
                OnView(new MenuFlyoutItem { Tag = "SmallIcons" }, new RoutedEventArgs());
                left.Columns[0] = left.Columns[0] with { Width = 330 };
                (left.Columns[0], left.Columns[1]) = (left.Columns[1], left.Columns[0]);
                left.Sort = "ModifiedText";
                left.Descending = true;
                left.Columns.Add(OptionalFileColumns[0] with { Width = 225 });
                left.TimePrecision = "S";
                left.TimeUtc = true;
                right.Columns.Add(new("CRC", "Properties[19]", 178));
                right.MarkMode = true;
                ActivatePanel(right);
                OnView(new MenuFlyoutItem { Tag = "List" }, new RoutedEventArgs());
                string location = Directory.CreateDirectory(Path.Combine(output, "recent")).FullName;
                await Navigate(location);
                SaveFavorite(0);
                SaveFavorite(9);
                SetFavorite(9, null);
                Check("one slot can be removed without clearing another",
                    favorites[0]?.Path == location && favorites[9] == null);
                RememberPath(transferDestinations, Path.Combine(output, "transfer"));
                RememberPath(extractDestinations, Path.Combine(output, "extract"));
                OnAutoRefresh(AutoRefreshMenu, new RoutedEventArgs());
                var original = windowBounds!;
                AppWindow.MoveAndResize(new RectInt32(original.X + 20, original.Y + 20, original.Width - 60, original.Height - 40));
                await Task.Delay(120);
                var resized = windowBounds;
                ((OverlappedPresenter)AppWindow.Presenter).Maximize();
                await Task.Delay(120);
                Check("maximizing remembers the normal window bounds", resized != null && resized != original &&
                    windowBounds == resized with { Maximized = true });
                Check("normal window close receives the requested pane and theme preferences",
                    twoPanels && activePanel == right && WindowHost.RequestedTheme == ElementTheme.Dark && Math.Abs(splitRatio - .63) < .001);
            }
            else if (mode == "read")
            {
                Check("single-click navigation and hidden bars survive restart without reserving rows",
                    singleClick && CommandBand.Visibility == Visibility.Collapsed && StatusBand.Visibility == Visibility.Collapsed &&
                    Root.RowDefinitions[2].ActualHeight == 0 && Root.RowDefinitions[5].ActualHeight == 0);
                Check("new process restores dark theme and the checked theme command",
                    WindowHost.RequestedTheme == ElementTheme.Dark && ((ToggleMenuFlyoutItem)ThemeMenu.Items[2]).IsChecked);
                Check("new process restores visible panes, divider and split ratio",
                    twoPanels && TwoPanelsMenu.IsChecked && right.ListHost.Visibility == Visibility.Visible &&
                    panelDivider.Visibility == Visibility.Visible && Math.Abs(splitRatio - .63) < .001);
                Check("new process restores independent view, sort, selection mode and columns",
                    left.View == "SmallIcons" && left.List is GridView && left.Sort == "ModifiedText" && left.Descending &&
                    left.Columns[0].Property == "ModifiedText" && left.Columns[1].Width == 330 &&
                    right.View == "List" && right.List is ListView && right.MarkMode &&
                    right.List.SelectionMode == ListViewSelectionMode.Multiple && right.Columns.Contains(new("CRC", "Properties[19]", 178)));
                Check("new process restores optional filesystem column, timestamp settings and auto-refresh toggle",
                    left.Columns.Contains(OptionalFileColumns[0] with { Width = 225 }) && left.TimePrecision == "S" && left.TimeUtc &&
                    !autoRefresh && !AutoRefreshMenu.IsChecked);
                Check("new process restores distinct paths for navigation, transfer and extraction",
                    recentPaths.SequenceEqual([Path.Combine(output, "recent")]) &&
                    transferDestinations.SequenceEqual([Path.Combine(output, "transfer")]) &&
                    extractDestinations.SequenceEqual([Path.Combine(output, "extract")]));
                Check("new process restores the numbered favorite and applied settings",
                    favorites[0]?.Path == Path.Combine(output, "recent") && favorites[9] == null &&
                    !realFileIcons && gridLines && scalePercent == 90 && extractionMemoryLimit == 2048 * BytesPerMiB &&
                    left.RefreshIcons == null && right.RefreshIcons == null);
                string archivePath = Path.Combine(output, "source.7z");
                Check("new process restores work-folder policy and external command",
                    archiveWorkFolder.Mode == WorkFolderMode.Custom &&
                    archiveWorkFolder.Resolve(archivePath) == Path.Combine(output, "Работа с архивами") &&
                    editorCommand == TestExternalCommand(output));
                Check("current folder uses the physical archive path and removable-only falls back on a fixed drive",
                    new WorkFolder(WorkFolderMode.Current).Resolve(archivePath) == output &&
                    (archiveWorkFolder with { RemovableOnly = true }).Resolve(archivePath) == output);
                bool parsed = ExternalApplication.TryParse(editorCommand, out var command);
                string secondPath = Path.Combine(output, "ещё один [2].txt");
                Check("external launch preserves arguments and both Unicode file paths as separate tokens",
                    parsed && command!.Executable == Path.Combine(output, "Программа просмотра.exe") &&
                    command.CreateStartInfo(archivePath, secondPath).ArgumentList.SequenceEqual(["--wait", "a b", archivePath, secondPath]));
                Check("new process opens maximized and retains the stored normal position and size",
                    windowBounds == windowPreferences.Bounds && windowBounds?.Maximized == true &&
                    ((OverlappedPresenter)AppWindow.Presenter).State == OverlappedPresenterState.Maximized);
                Check("new window starts with fresh pane contents, back stack and selection",
                    right.Directory == left.Directory && left.History.Count == 0 && right.History.Count == 0 &&
                    left.ArchiveSession == null && right.ArchiveSession == null && left.List.SelectedItems.Count == 0 && right.List.SelectedItems.Count == 0);
            }
            else if (mode == "legacy")
            {
                Check("previous settings format preserves panes and uses defaults for later settings",
                    twoPanels && WindowHost.RequestedTheme == ElementTheme.Dark && left.View == "SmallIcons" &&
                    left.TimePrecision == "M" && !left.TimeUtc && autoRefresh && recentPaths.Count == 0 &&
                    windowBounds?.Maximized == false && favorites.All(location => location == null) &&
                    realFileIcons && !gridLines && scalePercent == 100 && extractionMemoryLimit == ulong.MaxValue);
            }
        }
        catch (Exception error)
        {
            checks.Add(new { name = "preferences diagnostic", passed = false, error = error.ToString() });
            Environment.ExitCode = 1;
        }
        finally
        {
            File.WriteAllText(Path.Combine(output, $"preferences-{mode}.json"), JsonSerializer.Serialize(checks, new JsonSerializerOptions { WriteIndented = true }));
            RequestClose();
        }
    }

    private static string TestExternalCommand(string output) =>
        "\"" + Path.Combine(output, "Программа просмотра.exe") + "\" --wait \"a b\"";
}
