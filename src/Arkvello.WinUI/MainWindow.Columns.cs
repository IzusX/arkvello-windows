using Arkvello.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Arkvello;

public sealed partial class MainWindow
{
    private static readonly Column[] OptionalFileColumns =
        [new("Дата создания", "Created", 210), new("Дата доступа", "Accessed", 210), new("Атрибуты", "AttributesText", 180)];

    private static bool ColumnInView(PanelState pane, Column column) => pane.ArchiveSession == null
        ? !column.Property.StartsWith("Properties[", StringComparison.Ordinal)
        : OptionalFileColumns.All(item => item.Property != column.Property);

    private void OnSort(object sender, RoutedEventArgs e)
    {
        if (!SelectionReady) return;
        string sort = (string)((MenuFlyoutItem)sender).Tag;
        activePanel.Descending = sort != "None" && activePanel.Sort == sort && !activePanel.Descending;
        activePanel.Sort = sort;
        ApplySort();
        BuildList();
        FocusFileList();
    }

    private void OnTimeDisplay(object sender, RoutedEventArgs e)
    {
        if (SelectionReady && sender is ToggleMenuFlyoutItem { Tag: string option })
        {
            if (option == "UTC") activePanel.TimeUtc = !activePanel.TimeUtc;
            else activePanel.TimePrecision = option;
            BuildList();
            FocusFileList();
        }
        UpdateTimeMenu();
    }

    private void UpdateTimeMenu()
    {
        foreach (var item in TimeMenu.Items.OfType<ToggleMenuFlyoutItem>())
            item.IsChecked = (string)item.Tag == "UTC" ? activePanel.TimeUtc : (string)item.Tag == activePanel.TimePrecision;
    }

    private async Task ChooseFilesystemColumns()
    {
        var choices = new ListView { SelectionMode = ListViewSelectionMode.Multiple, IsMultiSelectCheckBoxEnabled = true, MaxHeight = 320 };
        AutomationProperties.SetName(choices, "Дополнительные столбцы файлов");
        foreach (var column in OptionalFileColumns)
        {
            var choice = new ListViewItem { Content = column.Label, Tag = column };
            choices.Items.Add(choice);
            if (columns.Any(saved => saved.Property == column.Property)) choices.SelectedItems.Add(choice);
        }
        configuring = true;
        ContentDialogResult answer;
        try { answer = await NewDialog("Столбцы файлов", choices, "Применить", "Отмена").ShowAsync(); }
        finally { configuring = false; }
        if (closing) return;
        if (answer == ContentDialogResult.Primary)
            ApplyFilesystemColumns(choices.SelectedItems.Cast<ListViewItem>().Select(item => (Column)item.Tag).ToArray());
        FocusFileList();
    }

    private void ApplyFilesystemColumns(IReadOnlyList<Column> selected)
    {
        columns.RemoveAll(saved => OptionalFileColumns.Any(optional => optional.Property == saved.Property) &&
            selected.All(item => item.Property != saved.Property));
        foreach (var column in selected)
            if (columns.All(saved => saved.Property != column.Property)) columns.Add(column);
        if (columns.All(column => column.Property != activePanel.Sort) && activePanel.Sort != "None")
        {
            activePanel.Sort = "Name";
            activePanel.Descending = false;
        }
        ApplySort();
        BuildList();
    }

    private Dictionary<(Guid Session, uint Property), IReadOnlyDictionary<uint, ArchiveProperty>> propertyCache => activePanel.Properties;
    private uint[] SelectedProperties => columns.Where(c => c.Property.StartsWith("Properties[", StringComparison.Ordinal)).Select(c => uint.Parse(c.Property[11..^1], System.Globalization.CultureInfo.InvariantCulture)).ToArray();
    private static ArchiveResult LoadSessionColumns(ArchiveSession session, uint[] selected, ArchiveJob job,
        Dictionary<uint, IReadOnlyDictionary<uint, ArchiveProperty>> loaded)
    {
        if (selected.Length == 0) return new(0, job.Issues);
        var available = session.Archive.ReadColumns().Select(c => c.Id).ToHashSet();
        foreach (uint property in selected.Where(available.Contains))
        {
            var result = session.Archive.ReadProperty(property, job);
            if (!result.Result.Succeeded) return result.Result;
            loaded.Add(property, result.Values);
        }
        return new(0, job.Issues);
    }
    private void RetainSessionColumns(ArchiveSession session, Dictionary<uint, IReadOnlyDictionary<uint, ArchiveProperty>> loaded)
    {
        foreach (var pair in loaded) propertyCache[(session.Identity, pair.Key)] = pair.Value;
    }
    private void DropSessionColumns(ArchiveSession session)
    {
        foreach (var key in propertyCache.Keys.Where(k => k.Session == session.Identity).ToArray()) propertyCache.Remove(key);
    }
    private static string PropertyLabel(ArchiveColumn column) => column.Name.Length > 0 ? column.Name : column.Id switch
    {
        3 => "Путь", 4 => "Имя в архиве", 6 => "Папка", 7 => "Размер в архиве", 8 => "Сжатый размер",
        9 => "Атрибуты", 10 => "Создан", 11 => "Открыт", 12 => "Изменён", 13 => "Непрерывный",
        15 => "Зашифрован", 19 => "CRC", 20 => "Тип", 22 => "Метод", 23 => "Исходная ОС",
        24 => "Файловая система", 25 => "Владелец", 26 => "Группа", 27 => "Блок", 28 => "Комментарий",
        31 => "Вложенные папки", 32 => "Вложенные файлы", 36 => "Смещение", 38 => "Блоков", 39 => "Томов",
        44 => "Физический размер", 45 => "Размер заголовков", 46 => "Контрольная сумма",
        53 => "POSIX-атрибуты", 54 => "Символьная ссылка", 55 => "Ошибка",
        _ => "Свойство " + column.Id
    };
    private async void OnColumns(object sender, RoutedEventArgs e)
    {
        if (!SelectionReady) return;
        if (archiveSession == null)
        {
            await ChooseFilesystemColumns();
            return;
        }
        var session = archiveSession;
        IReadOnlyList<ArchiveColumn> available = [];
        await RunOperation("Свойства архива", _ => { available = session.Archive.ReadColumns(); return new(0, []); }, showSuccess: false);
        if (closing || available.Count == 0) return;
        var choices = new ListView { SelectionMode = ListViewSelectionMode.Multiple, IsMultiSelectCheckBoxEnabled = true, MaxHeight = 320 };
        AutomationProperties.SetName(choices, "Дополнительные столбцы архива");
        foreach (var property in available)
        {
            var choice = new ListViewItem { Content = PropertyLabel(property), Tag = property };
            choices.Items.Add(choice);
            if (columns.Any(c => c.Property == "Properties[" + property.Id + "]")) choices.SelectedItems.Add(choice);
        }
        configuring = true;
        ContentDialogResult answer;
        try { answer = await NewDialog("Столбцы архива", choices, "Применить", "Отмена").ShowAsync(); }
        finally { configuring = false; }
        if (closing || answer != ContentDialogResult.Primary) return;
        var selected = choices.SelectedItems.Cast<ListViewItem>().Select(c => (ArchiveColumn)c.Tag).ToArray();
        var result = await RunOperation("Загрузка столбцов", job =>
        {
            foreach (var property in selected)
            {
                var key = (session.Identity, property.Id);
                if (propertyCache.ContainsKey(key)) continue;
                var loaded = session.Archive.ReadProperty(property.Id, job);
                if (!loaded.Result.Succeeded) return loaded.Result;
                propertyCache.Add(key, loaded.Values);
            }
            return new(0, job.Issues);
        }, showSuccess: false);
        if (closing || result?.Succeeded != true) return;
        var selectedKeys = selected.Select(property => $"Properties[{property.Id}]").ToHashSet();
        columns.RemoveAll(c => c.Property.StartsWith("Properties[", StringComparison.Ordinal) && !selectedKeys.Contains(c.Property));
        foreach (var property in selected)
        {
            string key = $"Properties[{property.Id}]";
            if (columns.All(c => c.Property != key)) columns.Add(new(PropertyLabel(property), key, 170));
        }
        ShowArchiveFolder();
    }
    private IReadOnlyDictionary<string, ArchiveProperty> EntryProperties(uint index)
    {
        var result = new Dictionary<string, ArchiveProperty>();
        if (archiveSession == null) return result;
        foreach (var pair in propertyCache)
            if (pair.Key.Session == archiveSession.Identity && pair.Value.TryGetValue(index, out ArchiveProperty? value)) result[pair.Key.Property.ToString()] = value;
        // Bindings for columns retained from another archive resolve to blank.
        foreach (var column in columns.Where(c => c.Property.StartsWith("Properties[", StringComparison.Ordinal))) result.TryAdd(column.Property[11..^1], new(0, "", 0));
        return result;
    }
    private async void OnEdit(object sender, RoutedEventArgs e) => await EditCurrent();
}
