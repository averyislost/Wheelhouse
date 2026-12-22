namespace Wheelhouse.IPod.Device;

/// <summary>
/// Copies the iPod's database folders (iPod_Control\iTunes, \Artwork, \Device) to the computer.
/// Only reads from the iPod. Required before any write to an iPod (project rule).
/// </summary>
public static class IpodBackup
{
    public static readonly string[] Folders = ["iTunes", "Artwork", "Device"];

    public static string DefaultBackupRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Wheelhouse", "iPod Backups");

    /// <summary>
    /// Copy the database folders into <c>backupRoot\yyyy-MM-dd HHmmss\iPod_Control\…</c> and return that folder.
    /// The result is laid out like an iPod, so <see cref="IpodDevice.TryOpen"/> can read it.
    /// </summary>
    public static string Create(IpodDevice device, string? backupRoot = null, DateTime? now = null)
    {
        backupRoot ??= DefaultBackupRoot;
        var stamp = Path.Combine(backupRoot, (now ?? DateTime.Now).ToString("yyyy-MM-dd HHmmss"));
        var target = stamp;
        for (var n = 2; Directory.Exists(target); n++) target = $"{stamp} ({n})";   // two backups in the same second
        var partial = target + ".partial";
        if (Directory.Exists(partial)) Directory.Delete(partial, true);

        foreach (var folder in Folders)
        {
            var from = Path.Combine(device.ControlDir, folder);
            if (Directory.Exists(from)) CopyDir(from, Path.Combine(partial, "iPod_Control", folder));
        }
        // Only a complete copy gets the final name, so a half-finished backup is never mistaken for a good one.
        Directory.Move(partial, target);
        IpodBackupStore.NoteMade(target);
        return target;
    }

    private static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from))
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: false);
        foreach (var dir in Directory.GetDirectories(from))
            CopyDir(dir, Path.Combine(to, Path.GetFileName(dir)));
    }
}
