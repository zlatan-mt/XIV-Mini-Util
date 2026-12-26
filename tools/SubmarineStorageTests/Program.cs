using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using XivMiniUtil.Models.Submarine;
using XivMiniUtil.Services.Submarine;

// Exercise the real disk worker without a game client or a five-second delay per check.
const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
var work = typeof(SubmarineDataStorage).GetField("_diskWork", flags)!;
var sync = typeof(SubmarineDataStorage).GetMethod("SynchronizeDisk", flags)!
    .CreateDelegate<Func<SubmarineDataStorage, bool, bool>>();
var time = new DateTime(2026, 9, 16, 4, 3, 2, DateTimeKind.Utc).AddTicks(1234567);
const ulong id = 10000000000000001;
var directory = Directory.CreateTempSubdirectory("XmuStorage-");
var path = Path.Combine(directory.FullName, "submarine_data.json");

SubmarineDataStorage Open(Action<string, string>? replace = null, Func<string, string>? read = null)
{
    var storage = new SubmarineDataStorage(path, new TestLog(), read, replace, shutdownRetryMilliseconds: 0);
    ((Task)work.GetValue(storage)!).GetAwaiter().GetResult();
    Check(storage.HasLoadedData, "initial load");
    return storage;
}

static void Check(bool valid, string step)
{
    if (!valid) throw new InvalidOperationException(step);
}

string Fixture(int count) => JsonSerializer.Serialize(Enumerable.Range(1, count).ToDictionary(
    i => id + (ulong)i - 1, i => new CharacterSubmarines
    {
        CharacterName = $"Fixture {i:D3}",
        RosterObservedAtUtc = time.AddDays(i),
        Submarines = Enumerable.Range(1, 4).Select(j => new SubmarineData
        {
            Name = $"Boat {i:D3}-{j}", Rank = (ushort)(80 + j), Status = SubmarineStatus.Exploring,
            RegisterTime = time.AddYears(-1).AddDays(j), ReturnTime = time.AddDays(i).AddHours(2 * j),
            LastNotifiedReturnTime = time.AddDays(i - 2).AddHours(j), ObservedAtUtc = time.AddDays(i),
        }).ToArray(),
    }), new JsonSerializerOptions { WriteIndented = true });

try
{
    var original = Fixture(1);
    File.WriteAllText(path, original, Encoding.Unicode);
    using (var storage = Open())
    {
        var stamp = File.GetLastWriteTimeUtc(path);
        var changed = original.Replace("Fixture 001", "Fixture 002");
        File.WriteAllText(path, changed, Encoding.Unicode);
        File.SetLastWriteTimeUtc(path, stamp);
        Check(sync(storage, false) && storage.Get(id)?.CharacterName == "Fixture 002", "same length and timestamp");

        using (var writer = Open((_, _) => throw new IOException()))
            writer.Update(id, "Recovered", writer.Get(id)!.Submarines, time.AddDays(2));
        Check(directory.GetFiles("*.pending.*.json").Length == 1, "failed save preserved");
        Check(sync(storage, false) && storage.Get(id)?.CharacterName == "Recovered", "pending on unchanged disk");
        Check(directory.GetFiles("*.pending.*.json").Length == 0, "pending consumed");

        File.WriteAllText(path, changed, Encoding.Unicode);
        Check(sync(storage, false) && storage.Get(id)?.CharacterName == "Fixture 002", "clean pre-merge snapshot");
        storage.Update(id, "Local", storage.Get(id)!.Submarines, time.AddDays(3));
        Check(sync(storage, false) && sync(storage, true) && storage.Get(id)?.CharacterName == "Local", "local save");
    }
    using (var restart = Open())
    {
        Check(restart.Get(id)?.CharacterName == "Local", "restart");
        File.WriteAllText(path, "{");
        Check(sync(restart, false) && restart.Get(id) == null && directory.GetFiles("*.corrupt.*.bak").Length == 1,
            "quarantine after successful read");
    }
    var reads = 0;
    using (var injected = Open(read: _ => ++reads == 2 ? throw new IOException() : original))
        Check(!sync(injected, false) && sync(injected, false) && reads == 3, "injected read failure and retry");

    // A file just over the snapshot limit must still be read in full, even after a cache hit.
    File.WriteAllText(path, original);
    using (var storage = Open())
    {
        foreach (var size in new[] { 1_048_576, 1_048_577 })
        {
            var padded = original.PadLeft(size);
            File.WriteAllText(path, padded);
            Check(sync(storage, false) && storage.Get(id)?.CharacterName == "Fixture 001", "padded file");
            File.WriteAllText(path, padded.Replace("Fixture 001", "Fixture 003"));
            Check(sync(storage, false) && storage.Get(id)?.CharacterName == "Fixture 003", "change at end");
            Check(sync(storage, false) && storage.Get(id)?.CharacterName == "Fixture 003", "unchanged file");
        }
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Check(!sync(storage, false) && storage.Get(id)?.CharacterName == "Fixture 003", "file locked");
        File.WriteAllText(path, original, Encoding.UTF8);
        Check(sync(storage, false) && storage.Get(id)?.CharacterName == "Fixture 001", "retry with UTF-8 BOM");
    }

    Console.WriteLine("Storage checks passed.");

    if (args.Contains("--bench"))
    {
        foreach (var count in new[] { 8, 40, 100 })
        {
            var input = Fixture(count);
            File.WriteAllText(path, input);
            using var storage = Open();
            for (var i = 0; i < 144; i++) Check(sync(storage, false), "warmup");
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            for (var i = 0; i < 720; i++) Check(sync(storage, false), "sync");
            var elapsed = Stopwatch.GetElapsedTime(start);
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Check(File.ReadAllText(path) == input, "unchanged file");
            Console.WriteLine($"{count} characters: {elapsed.TotalMicroseconds / 720:F2} us, {allocated / 720.0:F1} B/sync");
        }
    }
}
finally
{
    directory.Delete(recursive: true);
}

// Only the constructor and logging signatures are needed by the linked storage code.
sealed class TestLog : Dalamud.Plugin.Services.IPluginLog
{
    public void Warning(string message, params object[] values) { }
    public void Error(string message, params object[] values) => throw new InvalidOperationException(message);
}
namespace Dalamud.Plugin { public interface IDalamudPluginInterface { DirectoryInfo ConfigDirectory { get; } } }
namespace Dalamud.Plugin.Services
{
    public interface IPluginLog
    {
        void Warning(string message, params object[] values);
        void Error(string message, params object[] values);
    }
}
