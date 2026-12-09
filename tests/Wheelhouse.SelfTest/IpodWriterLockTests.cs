using System.Security.Cryptography;
using System.Text;
using Wheelhouse.IPod.Device;

namespace Wheelhouse.SelfTest;

/// <summary>One writer per iPod across windows/processes (host-side lock files only; nothing is created on an iPod).</summary>
public static class IpodWriterLockTests
{
    public static void Run(Check t)
    {
        Console.WriteLine("iPod writer lock:");
        var run = Guid.NewGuid().ToString("N");
        var id = "test-volume-identity-" + run;
        var lockDir = Path.Combine(Path.GetTempPath(), "wheelhouse-ipod-locks");
        string FileFor(string identity) =>
            Path.Combine(lockDir, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant() + ".lock");

        using (var first = IpodWriterLock.Acquire(id))
        {
            Exception? refusal = null;
            try { IpodWriterLock.Acquire(id).Dispose(); } catch (Exception e) { refusal = e; }
            t.True("a second writer for the same iPod is refused", refusal is InvalidOperationException);
            t.True("the refusal is plain and never names the iPod",
                refusal?.Message == "Already syncing this iPod in another Wheelhouse window." && !refusal.Message.Contains(run));
            t.True("the lock file lives only in the temp lock folder and is named by a hash", File.Exists(FileFor(id)));
            using var other = IpodWriterLock.Acquire("another-identity-" + run);
            t.True("a different iPod can be written at the same time", other is not null);
        }
        using (IpodWriterLock.Acquire(id))
            t.True("the lock is free again after release", true);
        t.True("released locks leave no file behind", !File.Exists(FileFor(id)));
    }
}
