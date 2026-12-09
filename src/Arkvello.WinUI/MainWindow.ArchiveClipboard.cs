using System.Runtime.InteropServices;
using Arkvello.Services;
using Windows.ApplicationModel.DataTransfer;

namespace Arkvello;

public sealed partial class MainWindow
{
    private bool CanCopyToClipboard => SelectionReady && (FilesystemReady || archiveSession != null) &&
        (list.SelectedItems.Count > 0 || CurrentItem() != null);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetClipboardSequenceNumber();

    private async Task CopyArchiveToClipboard(TemporaryCopies catalog, Action<DataPackage>? publish = null)
    {
        if (!CanCopyToClipboard || archiveSession is not { } session) return;
        var files = OperatedFiles();
        uint[] indices = ArchiveIndices(files);
        if (indices.Length == 0) return;
        string prefix = archivePrefix;
        string label = files.Length == 1 ? files[0].Name : $"Элементов: {files.Length:N0}";
        var batch = new ArchiveTransferBatch();
        bool published = false;
        uint originalClipboard = GetClipboardSequenceNumber();
        try
        {
            var result = await RunOperation("Подготовка файлов для буфера обмена", job =>
            {
                return batch.Prepare(session, indices, prefix, archiveWorkFolder.Resolve(session.RootPath), catalog, label, job);
            }, showSuccess: false, delayProgress: true, cancellationMessage: "Буфер обмена не изменился.");
            if (closing || result?.Succeeded != true) return;

            configuring = true;
            UpdateStatus();
            var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            package.SetStorageItems(await StorageItems(batch.Items), readOnly: true);
            if (closing) return;
            if (publish == null)
            {
                if (GetClipboardSequenceNumber() != originalClipboard)
                    throw new IOException("Содержимое буфера обмена изменилось во время подготовки файлов. Повторите копирование.");
                Clipboard.SetContent(package);
                published = true;
                Clipboard.Flush();
            }
            else
            {
                publish(package);
                published = true;
            }
            Status.Text = $"Скопировано в буфер: {files.Length:N0}.";
        }
        catch (Exception error) { if (!closing) ShowError(error.Message); }
        finally
        {
            FinishArchiveTransfer(batch, published);
            configuring = false;
            UpdateFileCommands();
            if (closing) Close();
        }
    }

    private void FinishArchiveTransfer(ArchiveTransferBatch batch, bool preserve)
    {
        try { batch.Finish(preserve); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (!closing) ShowError("Не удалось удалить временную папку: " + batch.Folder + "\n" + error.Message);
        }
    }

    private static async Task<bool> ClipboardUsesCopy(TemporaryCopy copy)
    {
        if (copy.ClipboardTree == null || copy.Drag) return false;
        var data = Clipboard.GetContent();
        if (!data.Contains(StandardDataFormats.StorageItems)) return false;
        var items = await data.GetStorageItemsAsync();
        string prefix = Path.TrimEndingDirectorySeparator(copy.Folder) + Path.DirectorySeparatorChar;
        return items.Any(item => item.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }
}
