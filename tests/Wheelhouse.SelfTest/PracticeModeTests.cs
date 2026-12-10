using Wheelhouse.Core.Library;
using Wheelhouse.Core.Models;
using Wheelhouse.Core.Tags;

namespace Wheelhouse.SelfTest;

/// <summary>
/// The Debug practice modes use <see cref="TagEditor.LibraryOnly"/>: ratings, Get Info edits and Undo change the
/// (temp) library but never the music files. A made-up "song" file in a temp folder must stay byte-for-byte the same.
/// </summary>
public static class PracticeModeTests
{
    public static void Run(Check t)
    {
        Console.WriteLine("practice mode: edits never touch music files:");
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "wheelhouse-practice-edit-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            var path = Path.Combine(folder, "song.mp3");
            var bytes = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };   // not a real MP3: a real writer would fail or change it
            File.WriteAllBytes(path, bytes);
            var stamp = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(path, stamp);

            var library = new MusicLibrary(null);
            library.AddOrUpdateFromScan([new Track { Path = path, Title = "Before", Artist = "Someone", Album = "Album", DurationMs = 1000, FileSize = bytes.Length }]);
            var id = library.Snapshot().Single().Id;
            var editor = TagEditor.LibraryOnly(library);

            var rating = editor.Apply([id], new TagEdit { Stars = 4 });
            var info = editor.Apply([id], new TagEdit { Title = "After" });
            t.True("practice edit: no file failures reported", rating.Failures.Count == 0 && info.Failures.Count == 0);
            t.Equal("practice edit: library gets the new title", "After", library.Get(id)!.Title);
            t.Equal("practice edit: library gets the rating", 80, library.Get(id)!.Rating);
            t.True("practice edit: undo is offered", editor.CanUndo);
            editor.Undo();
            t.Equal("practice undo: library title back", "Before", library.Get(id)!.Title);
            t.True("practice edit: music file bytes unchanged", File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes));
            t.Equal("practice edit: music file not saved to (same modified time)", stamp, File.GetLastWriteTimeUtc(path));
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* temp; the OS cleans it */ }
        }
    }
}
