namespace Arkvello.Services;

internal enum WorkFolderMode { System, Current, Custom }

internal sealed record WorkFolder(WorkFolderMode Mode = WorkFolderMode.System, string Folder = "", bool RemovableOnly = false)
{
    public string Resolve(string archivePath)
    {
        var mode = Mode;
        if (RemovableOnly)
        {
            string volume = Path.GetPathRoot(archivePath)!;
            if (volume.Length != 3 || new DriveInfo(volume).DriveType is not (DriveType.Removable or DriveType.CDRom))
                mode = WorkFolderMode.Current;
        }
        return mode switch
        {
            WorkFolderMode.Current => Path.GetDirectoryName(archivePath)!,
            WorkFolderMode.Custom when IsValidPath(Folder) => Path.GetFullPath(Folder),
            WorkFolderMode.Custom => throw new IOException("Укажите полный путь к рабочей папке в настройках."),
            _ => Path.Combine(Path.GetTempPath(), "Arkvello")
        };
    }

    public static bool IsValidPath(string? path)
    {
        if (!Path.IsPathFullyQualified(path.AsSpan())) return false;
        try { _ = Path.GetFullPath(path!); return true; }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { return false; }
    }
}
