namespace Jellyfin.Plugin.RequestAvailable.Data;

/// <summary>Files with email addresses or keys in them, which only the account Jellyfin runs as should be able to open.</summary>
public static class PrivateFile
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>Replaces a file in one step, so it's never half written or readable by others.</summary>
    public static void Write(string path, string text)
    {
        var tmp = path + ".tmp";
        File.Delete(tmp);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = OwnerOnly;
        }

        using (var writer = new StreamWriter(tmp, options))
        {
            writer.Write(text);
        }

        File.Move(tmp, path, true);
    }

    /// <summary>
    /// Takes other accounts' access away from an existing file. Does nothing on Windows, where the folder's permissions apply,
    /// and on drives that don't support it.
    /// </summary>
    public static void Restrict(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.SetUnixFileMode(path, OwnerOnly);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Restricts a file and the copies kept of it, such as "users.json.broken-...".</summary>
    public static void RestrictAll(string path)
    {
        foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + "*"))
        {
            Restrict(file);
        }
    }
}
