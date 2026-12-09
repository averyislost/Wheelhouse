// Follows iOpenPod's storage transaction order (src/storage/_transactions.py execute/restore and
// src/iOpenPod/app/services/library_resources.py transaction), Copyright (C) 2025-2026 John Gibbons,
// GPL-3.0-or-later. Simplified: one journal, no elevated volume flush.

using System.Security.Cryptography;
using System.Text.Json;

namespace Wheelhouse.IPod.Device;

/// <summary>
/// A file to put on the iPod: from a file on this PC, from bytes in memory, or (both given) the first
/// <paramref name="PrefixLength"/> bytes of <paramref name="SourceFile"/> followed by <paramref name="Data"/>, which is
/// how new cover pictures are added to the end of an existing .ithmb file without changing its existing bytes.
/// </summary>
public sealed record IpodWrite(string Path, string? SourceFile = null, byte[]? Data = null, long PrefixLength = 0)
{
    public bool IsAppend => SourceFile is not null && Data is not null;
    public long Length => IsAppend ? PrefixLength + Data!.LongLength : Data?.LongLength ?? new FileInfo(SourceFile!).Length;
}

/// <summary>
/// How far copying to the iPod has got: reported once before each file is staged (<paramref name="FilesDone"/> counts the
/// files already staged) and once more at the end, when <c>FilesDone == FilesTotal</c>. <paramref name="CurrentSource"/>
/// is the file on this PC being copied next (null for the end report and for files built in memory).
/// </summary>
public sealed record IpodCopyProgress(int FilesDone, int FilesTotal, long BytesDone, long BytesTotal, string? CurrentSource);

/// <summary>What the target must look like right before publishing (null hash = must not exist).</summary>
public sealed record IpodPrecondition(string Path, string? Sha256);

/// <summary>
/// An all-or-nothing change to the iPod's files, in iOpenPod's order:
/// 1. every new file is copied into a recovery folder on the iPod and checked;
/// 2. the journal says "publishing", then the copies are moved into place (songs first, the database last);
/// 3. files to remove are moved into the recovery folder (not deleted);
/// 4. the journal says "committed", then the recovery folder is deleted.
/// If anything fails before step 4, everything is put back as it was. If Wheelhouse or the PC stops mid-way,
/// <see cref="Recover"/> finishes the job on the next connect (undo when "publishing", clean up otherwise).
/// </summary>
public sealed class IpodTransaction
{
    public const string RecoveryFolder = ".wheelhouse-recovery";
    private const string JournalName = "transaction.json";

    private readonly string _root;
    public List<IpodWrite> Writes { get; } = [];
    /// <summary>iPod paths to remove (relative, "/" separated). Each must still match its expected hash.</summary>
    public List<IpodPrecondition> Removals { get; } = [];
    /// <summary>Files that must be unchanged (for example the iTunesDB this change was built from).</summary>
    public List<IpodPrecondition> Preconditions { get; } = [];
    /// <summary>Test hook: called before each publish step with its index (throw to simulate a failure).</summary>
    public Action<int>? BeforePublishStep { get; set; }
    /// <summary>Test hook: on failure, leave everything as a power cut would (no restore) so <see cref="Recover"/> can be tested.</summary>
    public bool SimulateCrash { get; set; }

    public IpodTransaction(string ipodRoot) => _root = ipodRoot;

    private sealed record Entry(string Path, string? Stage, string? Backup, string? After);
    private sealed record Journal(string State, List<Entry> Entries);

    private string Full(string relative)
    {
        if (relative.Length == 0 || relative.Contains('\\') || relative.Contains(':') || relative.StartsWith('/')
            || relative.Split('/').Any(p => p is "" or "." or ".."))
            throw new ArgumentException($"\"{relative}\" isn't a valid iPod path.");
        return System.IO.Path.Combine(_root, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
    }

    public static string Sha256Of(string file)
    {
        using var s = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(s));
    }

    private static string Sha256Of(IpodWrite w)
    {
        if (!w.IsAppend) return w.Data is { } d ? Convert.ToHexString(SHA256.HashData(d)) : Sha256Of(w.SourceFile!);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using (var input = new FileStream(w.SourceFile!, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
        {
            if (input.Length < w.PrefixLength) throw new IOException($"{w.Path} is shorter than expected.");
            var buffer = new byte[1 << 20];
            for (var left = w.PrefixLength; left > 0;)
            {
                var n = input.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                if (n == 0) throw new EndOfStreamException();
                hash.AppendData(buffer, 0, n);
                left -= n;
            }
        }
        hash.AppendData(w.Data!);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private void Check(IEnumerable<IpodPrecondition> conditions)
    {
        foreach (var c in conditions)
        {
            var full = Full(c.Path);
            var actual = File.Exists(full) ? Sha256Of(full) : null;
            if (!string.Equals(actual, c.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"{c.Path} changed on the iPod since it was read. Nothing was changed; reload the iPod and try again.");
        }
    }

    /// <summary>
    /// Run the transaction. Throws (with everything restored) if it can't complete. <paramref name="cancel"/> is only
    /// honoured while files are being staged; once publishing starts the change always finishes (a half-published change
    /// would have to be undone, which is riskier than finishing). A stop throws <see cref="OperationCanceledException"/>
    /// with the iPod exactly as it was.
    /// </summary>
    public void Execute(IProgress<IpodCopyProgress>? progress = null, CancellationToken cancel = default)
    {
        if (Writes.Count == 0 && Removals.Count == 0) throw new InvalidOperationException("Nothing to change.");
        var keys = Writes.Select(w => w.Path).Concat(Removals.Select(r => r.Path)).Select(p => p.ToLowerInvariant()).ToList();
        if (keys.Distinct().Count() != keys.Count) throw new ArgumentException("The same iPod file appears twice in one change.");
        Recover(_root);   // never start on top of an unfinished change

        Check(Preconditions);
        Check(Removals);
        var need = Writes.Sum(w => w.Length) * 2 + (1 << 20);    // staged copy + backups of replaced files, roughly
        var drive = new DriveInfo(System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(_root))!);
        if (drive.IsReady && drive.AvailableFreeSpace < need)
            throw new IOException($"Not enough free space on the iPod (needs about {need / 1048576} MB).");

        var folder = System.IO.Path.Combine(_root, RecoveryFolder, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var entries = new List<Entry>();
        var journalPath = System.IO.Path.Combine(folder, JournalName);
        try
        {
            // 1. Stage and back up.
            var bytesTotal = Writes.Sum(w => w.Length);
            long bytesDone = 0;
            for (var i = 0; i < Writes.Count; i++)
            {
                var w = Writes[i];
                progress?.Report(new IpodCopyProgress(i, Writes.Count, bytesDone, bytesTotal, w.SourceFile));
                cancel.ThrowIfCancellationRequested();
                var target = Full(w.Path);
                var stage = $"stage-{i}";
                var stagePath = System.IO.Path.Combine(folder, stage);
                if (w.IsAppend) CopyPrefixThenData(w.SourceFile!, w.PrefixLength, w.Data!, stagePath);
                else if (w.Data is { } data) WriteDurably(stagePath, data);
                else CopyDurably(w.SourceFile!, stagePath);
                var hash = Sha256Of(w);
                if (!string.Equals(Sha256Of(stagePath), hash, StringComparison.OrdinalIgnoreCase))
                    throw new IOException($"The copy of {w.Path} on the iPod doesn't match the original.");
                string? backup = null;
                if (File.Exists(target))
                {
                    backup = $"backup-{i}";
                    CopyDurably(target, System.IO.Path.Combine(folder, backup));
                }
                entries.Add(new Entry(w.Path, stage, backup, hash));
                bytesDone += w.Length;
            }
            progress?.Report(new IpodCopyProgress(Writes.Count, Writes.Count, bytesTotal, bytesTotal, null));
            cancel.ThrowIfCancellationRequested();   // the last chance to stop: nothing has been published yet
            for (var j = 0; j < Removals.Count; j++) entries.Add(new Entry(Removals[j].Path, null, $"removed-{j}", null));
            SaveJournal(journalPath, new Journal("prepared", entries));

            // 2. Publish: recheck what this change was built from, then move copies into place.
            Check(Preconditions);
            Check(Removals);
            SaveJournal(journalPath, new Journal("publishing", entries));
            var step = 0;
            foreach (var e in entries.Where(e => e.Stage is not null))
            {
                BeforePublishStep?.Invoke(step++);
                var target = Full(e.Path);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
                File.Move(System.IO.Path.Combine(folder, e.Stage!), target, overwrite: true);
            }
            foreach (var e in entries.Where(e => e.Stage is not null))
                if (!string.Equals(Sha256Of(Full(e.Path)), e.After, StringComparison.OrdinalIgnoreCase))
                    throw new IOException($"{e.Path} doesn't match after saving.");
            // 3. Removals go into the recovery folder until the change is committed.
            foreach (var e in entries.Where(e => e.Stage is null))
            {
                BeforePublishStep?.Invoke(step++);
                File.Move(Full(e.Path), System.IO.Path.Combine(folder, e.Backup!));
            }
            SaveJournal(journalPath, new Journal("committed", entries));
        }
        catch
        {
            if (!SimulateCrash)
            {
                Restore(folder, entries);
                // Restored: the recovery copies are no longer needed (iOpenPod's finalize_restored).
                try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                TryDeleteEmpty(System.IO.Path.Combine(_root, RecoveryFolder));
            }
            throw;
        }
        // 4. Clean up. A failure here is harmless: Recover() finishes it next time.
        try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        TryDeleteEmpty(System.IO.Path.Combine(_root, RecoveryFolder));
    }

    /// <summary>
    /// Finish any unfinished change left on the iPod: undo it if it was being published, otherwise just clean up.
    /// Returns true if something was undone.
    /// </summary>
    public static bool Recover(string ipodRoot)
    {
        var parent = System.IO.Path.Combine(ipodRoot, RecoveryFolder);
        if (!Directory.Exists(parent)) return false;
        var undone = false;
        var tx = new IpodTransaction(ipodRoot);
        foreach (var folder in Directory.GetDirectories(parent))
        {
            var journalPath = System.IO.Path.Combine(folder, JournalName);
            Journal? journal = null;
            if (File.Exists(journalPath))
                journal = JsonSerializer.Deserialize<Journal>(File.ReadAllText(journalPath))
                    ?? throw new IOException("An unfinished iPod change has an unreadable journal; nothing was touched.");
            if (journal?.State == "publishing") { tx.Restore(folder, journal.Entries); undone = true; }
            Directory.Delete(folder, recursive: true);
        }
        TryDeleteEmpty(parent);
        return undone;
    }

    /// <summary>Put every file back: published targets return to their backups (or are deleted if new); removed files return.</summary>
    private void Restore(string folder, List<Entry> entries)
    {
        foreach (var e in entries)
        {
            var target = Full(e.Path);
            var backup = e.Backup is null ? null : System.IO.Path.Combine(folder, e.Backup);
            if (e.Stage is null)
            {
                // A removal: bring it back if it was moved away.
                if (backup is not null && File.Exists(backup) && !File.Exists(target)) File.Move(backup, target);
                continue;
            }
            var stage = System.IO.Path.Combine(folder, e.Stage);
            if (File.Exists(stage)) continue;   // never published
            if (backup is null) { if (File.Exists(target)) File.Delete(target); }   // a new file: remove it
            else if (File.Exists(backup)) File.Move(backup, target, overwrite: true);
            // else: already put back by an earlier, interrupted restore — leave it.
        }
        var journalPath = System.IO.Path.Combine(folder, JournalName);
        if (Directory.Exists(folder)) SaveJournal(journalPath, new Journal("restored", entries));
    }

    private static void SaveJournal(string path, Journal journal) =>
        WriteDurably(path, JsonSerializer.SerializeToUtf8Bytes(journal));

    private static void WriteDurably(string path, byte[] data)
    {
        var temp = path + ".tmp";
        using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(data);
            fs.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }

    private static void CopyDurably(string source, string destination)
    {
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20);
        input.CopyTo(output, 1 << 20);
        output.Flush(flushToDisk: true);
    }

    private static void CopyPrefixThenData(string source, long prefix, byte[] data, string destination)
    {
        using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
        using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
        {
            var buffer = new byte[1 << 20];
            for (var left = prefix; left > 0;)
            {
                var n = input.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                if (n == 0) throw new EndOfStreamException($"{source} is shorter than expected.");
                output.Write(buffer, 0, n);
                left -= n;
            }
            output.Write(data);
            output.Flush(flushToDisk: true);
        }
    }

    private static void TryDeleteEmpty(string dir)
    {
        try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); }
        catch (IOException) { }
    }
}
