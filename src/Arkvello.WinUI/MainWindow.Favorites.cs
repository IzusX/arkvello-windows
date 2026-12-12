using Arkvello.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Arkvello;

public sealed partial class MainWindow
{
    private sealed record FavoriteMember(uint Index, string Path, ArchiveOpenMode Mode = ArchiveOpenMode.Automatic);
    // A null chain is a filesystem folder. An empty chain is the root archive.
    private sealed record FavoriteLocation(string Path, string Prefix = "", FavoriteMember[]? Chain = null, ArchiveOpenMode Mode = ArchiveOpenMode.Automatic);
    private readonly FavoriteLocation?[] favorites = new FavoriteLocation?[10];

    private void RestoreFavorites(FavoriteLocation?[]? saved)
    {
        if (saved == null) return;
        for (int i = 0; i < Math.Min(favorites.Length, saved.Length); i++)
        {
            if (saved[i] is { Path: { Length: > 0 and <= 32767 }, Prefix: not null } location &&
                !location.Path.Contains('\0') && Path.IsPathFullyQualified(location.Path) &&
                (location.Chain == null || location.Chain.All(member => member?.Path is { Length: > 0 })))
                favorites[i] = location;
        }
    }

    private void InitializeFavorites()
    {
        for (int slot = 0; slot < favorites.Length; slot++)
        {
            int index = slot;
            var save = new MenuFlyoutItem { KeyboardAcceleratorTextOverride = $"Alt+Shift+{slot}" };
            save.Click += (_, _) => SaveFavorite(index);
            SaveFavoriteMenu.Items.Add(save);
            var remove = new MenuFlyoutItem();
            remove.Click += (_, _) => SetFavorite(index, null);
            RemoveFavoriteMenu.Items.Add(remove);
            var open = new MenuFlyoutItem { KeyboardAcceleratorTextOverride = $"Alt+{slot}" };
            open.Click += async (_, _) => await OpenFavorite(index);
            FavoritesMenu.Items.Add(open);
        }
        UpdateFavoritesMenu();
    }

    private void UpdateFavoritesMenu()
    {
        RemoveFavoriteMenu.IsEnabled = favorites.Any(location => location != null);
        for (int slot = 0; slot < favorites.Length; slot++)
        {
            var location = favorites[slot];
            string path = location == null ? "Пусто" : location.Chain == null ? location.Path :
                string.Join(" › ", new[] { location.Path }.Concat(location.Chain.Select(member => member.Path))
                    .Concat(location.Prefix.Length == 0 ? [] : new[] { location.Prefix }));
            string label = $"{slot}  {path}";
            foreach (var item in new[] {
                (MenuFlyoutItem)SaveFavoriteMenu.Items[slot], (MenuFlyoutItem)RemoveFavoriteMenu.Items[slot],
                (MenuFlyoutItem)FavoritesMenu.Items[slot + 3] })
            {
                item.Text = label.Length > 78 ? label[..34] + "…" + label[^43..] : label;
                AutomationProperties.SetName(item, label);
                ToolTipService.SetToolTip(item, label);
                item.IsEnabled = location != null || ReferenceEquals(item, SaveFavoriteMenu.Items[slot]);
            }
        }
    }

    private void SaveFavorite(int slot)
    {
        if (!SelectionReady) return;
        if (archiveSession == null)
        {
            if (activePanel.DirectoryAvailable) SetFavorite(slot, new(directory));
            return;
        }
        var chain = new Stack<FavoriteMember>();
        var level = archiveSession;
        for (; level.Parent is { } parent; level = parent)
        {
            uint index = level.ParentIndex!.Value;
            chain.Push(new(index, parent.Entries.Single(item => item.Index == index).Path, level.Mode));
        }
        SetFavorite(slot, new(archiveSession.RootPath, archivePrefix, [.. chain], level.Mode));
    }

    private void SetFavorite(int slot, FavoriteLocation? location)
    {
        if (!SelectionReady) return;
        var saved = (FavoriteLocation?[])favorites.Clone();
        saved[slot] = location;
        if (!StoreWindowPreferences(CaptureWindowPreferences(twoPanels) with { Favorites = saved }))
        {
            ShowError("Не удалось сохранить избранное. Проверьте доступ к папке настроек Arkvello.");
            return;
        }
        favorites[slot] = location;
        UpdateFavoritesMenu();
    }

    private async Task OpenFavorite(int slot)
    {
        if (!SelectionReady || favorites[slot] is not { } target) return;
        if (target.Chain == null)
        {
            await NavigateDirectory(activePanel, target.Path, remember: true);
            if (!closing) FocusFileList();
            return;
        }
        var levels = new List<ArchiveSession>();
        var properties = new List<Dictionary<uint, IReadOnlyDictionary<uint, ArchiveProperty>>>();
        uint[] selectedProperties = SelectedProperties;
        try
        {
            var result = await RunOperation("Открытие избранного", job =>
            {
                var opened = job.OpenWithPasswordRetry(() => ArchiveSession.Open(target.Path, job, mode: target.Mode));
                if (opened.Value is { } root) levels.Add(root);
                if (!opened.Result.Succeeded || opened.Value == null) return opened.Result;
                foreach (var member in target.Chain)
                {
                    job.ThrowIfCancellationRequested();
                    var parent = levels[^1];
                    var matches = parent.Entries.Where(item => !item.IsDirectory && item.Path == member.Path).ToArray();
                    var entry = matches.Length == 1 ? matches[0] : matches.FirstOrDefault(item => item.Index == member.Index);
                    if (entry == null) throw new IOException("Вложенный архив из избранного не найден: " + member.Path);
                    string path = entry.Path.Replace('\\', '/');
                    string folder = path[..(path.LastIndexOf('/') + 1)];
                    string work = archiveWorkFolder.Resolve(target.Path);
                    var nested = job.OpenWithPasswordRetry(() => parent.OpenChild(entry.Index, job, folder, work, member.Mode));
                    if (nested.Value is { } child) levels.Add(child);
                    if (!nested.Result.Succeeded || nested.Value == null) return nested.Result;
                }
                if (!ArchiveFolderExists(levels[^1], target.Prefix))
                    throw new IOException("Папка из избранного больше не найдена в архиве.");
                foreach (var level in levels)
                {
                    var loaded = new Dictionary<uint, IReadOnlyDictionary<uint, ArchiveProperty>>();
                    var outcome = LoadSessionColumns(level, selectedProperties, job, loaded);
                    if (!outcome.Succeeded) return outcome;
                    properties.Add(loaded);
                }
                return new(0, job.Issues);
            }, showSuccess: false, delayProgress: true, cancellationMessage: "Переход в избранное отменён.");
            if (closing || result?.Succeeded != true || levels.Count == 0) return;
            if (Location.Length > 0) history.Push(CurrentLocation);
            RememberPath(recentPaths, target.Path);
            CloseArchives();
            archiveSession = levels[^1];
            archivePrefix = target.Prefix;
            for (int i = 0; i < levels.Count; i++) RetainSessionColumns(levels[i], properties[i]);
            levels.Clear(); // The active pane now owns the chain.
            UpdateFolderWatch(activePanel);
            ShowArchiveFolder();
            UpdateStatus();
        }
        finally
        {
            for (int i = levels.Count - 1; i >= 0; i--) levels[i].Dispose();
        }
    }
}
