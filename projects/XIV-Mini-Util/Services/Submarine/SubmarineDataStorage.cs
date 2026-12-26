using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using System.Buffers;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using XivMiniUtil.Models.Submarine;

namespace XivMiniUtil.Services.Submarine;

public sealed class SubmarineDataStorage : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _storagePath;
    private readonly string _tempStoragePath;
    private readonly IPluginLog _pluginLog;
    private readonly object _lock = new();
    private readonly Mutex _fileMutex;
    private readonly Func<string, string>? _readFile;
    private readonly Action<string, string> _replaceFile;
    private readonly long _shutdownRetryMilliseconds;

    private (byte[] Bytes, Dictionary<ulong, CharacterSubmarines> Characters)? _lastRead;
    private IReadOnlyDictionary<ulong, CharacterSubmarines> _cache =
        new ReadOnlyDictionary<ulong, CharacterSubmarines>(new Dictionary<ulong, CharacterSubmarines>());
    private readonly Dictionary<ulong, DirtyCharacter> _dirty = new();
    private long _firstDirty;
    private long _lastDirty;
    private long _nextDiskCheck;
    private Task _diskWork = Task.CompletedTask;
    private volatile bool _initialReadCompleted;
    private bool _saveRequested;
    private bool _disposed;

    public SubmarineDataStorage(IDalamudPluginInterface pluginInterface, IPluginLog pluginLog)
        : this(Path.Combine(pluginInterface.ConfigDirectory.FullName, "submarine_data.json"), pluginLog)
    {
    }

    internal SubmarineDataStorage(string path, IPluginLog pluginLog,
        Func<string, string>? readFile = null, Action<string, string>? replaceFile = null,
        long shutdownRetryMilliseconds = 5000)
    {
        _storagePath = Path.GetFullPath(path);
        _tempStoragePath = $"{_storagePath}.{Guid.NewGuid():N}.tmp";
        _pluginLog = pluginLog;
        _shutdownRetryMilliseconds = shutdownRetryMilliseconds;
        _readFile = readFile;
        _replaceFile = replaceFile ?? ((source, destination) => File.Move(source, destination, true));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_storagePath.ToLowerInvariant())));
        _fileMutex = new Mutex(false, $"Local\\XivMiniUtil.SubmarineStorage.{hash}");
        CheckAndSaveIfNeeded();
    }

    internal bool HasLoadedData => _initialReadCompleted;

    public void Dispose()
    {
        Task finalWork;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            finalWork = _diskWork = _diskWork.ContinueWith(_ =>
            {
                try
                {
                    if (_dirty.Count == 0) return;
                    var deadline = Environment.TickCount64 + _shutdownRetryMilliseconds;
                    while (!SynchronizeDisk(save: true))
                    {
                        if (Environment.TickCount64 >= deadline)
                        {
                            PreservePendingChanges();
                            break;
                        }
                        Thread.Sleep(50);
                    }
                }
                finally
                {
                    _fileMutex.Dispose();
                }
            }, TaskScheduler.Default);
        }
        finalWork.GetAwaiter().GetResult();
    }

    public void Save()
    {
        lock (_lock)
        {
            if (_disposed || _dirty.Count == 0) return;
            _saveRequested = true;
            _nextDiskCheck = 0;
            ScheduleDiskWork(Environment.TickCount64);
        }
    }

    public void Update(ulong contentId, string characterName, IReadOnlyList<SubmarineData> submarines, DateTime observedAtUtc)
    {
        lock (_lock)
        {
            if (_disposed) return;
            var existing = _cache.GetValueOrDefault(contentId);
            var previous = existing?.Submarines.ToDictionary(Key);
            if (previous == null && submarines.Count == 0) return;
            var rosterChanged = previous == null || previous.Count != submarines.Count;
            var updated = new SubmarineData[submarines.Count];
            for (var index = 0; index < updated.Length; index++)
            {
                var submarine = submarines[index];
                var prior = previous?.GetValueOrDefault(Key(submarine));
                rosterChanged |= prior == null;
                var observation = submarine with { LastNotifiedReturnTime = prior?.LastNotifiedReturnTime ?? submarine.LastNotifiedReturnTime };
                updated[index] = prior != null && SameObservation(prior, observation)
                    ? prior
                    : observation with { ObservedAtUtc = observedAtUtc };
            }
            if (!rosterChanged && existing!.CharacterName == characterName && updated.SequenceEqual(existing.Submarines)) return;

            var value = new CharacterSubmarines
            {
                CharacterName = characterName,
                Submarines = Array.AsReadOnly(updated),
                RosterObservedAtUtc = rosterChanged || existing!.CharacterName != characterName
                    ? observedAtUtc : existing.RosterObservedAtUtc,
            };
            if (_dirty.Count == 0) _firstDirty = Environment.TickCount64;
            _lastDirty = Environment.TickCount64;
            var baseline = _dirty.TryGetValue(contentId, out var pending) ? pending.Baseline : existing;
            _dirty[contentId] = new(baseline, value);
            var snapshot = new Dictionary<ulong, CharacterSubmarines>(_cache) { [contentId] = value };
            Publish(snapshot);
        }
    }

    public IReadOnlyDictionary<ulong, CharacterSubmarines> GetAll()
    {
        lock (_lock)
        {
            ScheduleDiskWork(Environment.TickCount64);
            return _cache;
        }
    }

    public CharacterSubmarines? Get(ulong contentId)
    {
        lock (_lock)
            return _cache.GetValueOrDefault(contentId);
    }

    public void CheckAndSaveIfNeeded()
    {
        lock (_lock)
            ScheduleDiskWork(Environment.TickCount64);
    }

    private void ScheduleDiskWork(long now)
    {
        if (_disposed || !_diskWork.IsCompleted || now < _nextDiskCheck) return;
        var save = _dirty.Count != 0 && (_saveRequested || now - _lastDirty >= 30000 || now - _firstDirty >= 60000);
        _saveRequested = false;
        _nextDiskCheck = now + 5000;
        _diskWork = Task.Run(() =>
        {
            if (SynchronizeDisk(save)) return;
            lock (_lock)
                _saveRequested |= save;
        });
    }

    private bool SynchronizeDisk(bool save)
    {
        try
        {
            if (!TryAcquireFileLock()) return false;
            try
            {
                var disk = ReadCacheFromDisk();
                Dictionary<ulong, DirtyCharacter> pending;
                lock (_lock)
                    pending = new(_dirty);

                var recoveryFiles = MergePendingFiles(disk);
                if (save)
                    foreach (var (id, change) in pending)
                        disk[id] = Merge(disk.GetValueOrDefault(id), change);
                if (recoveryFiles.Count != 0 || save && pending.Count != 0)
                    WriteCacheToDisk(disk);
                foreach (var file in recoveryFiles)
                    DeletePendingFile(file);

                lock (_lock)
                {
                    if (save)
                    {
                        foreach (var (id, change) in pending)
                        {
                            var current = _dirty[id];
                            if (ReferenceEquals(current, change))
                                _dirty.Remove(id);
                            else
                            {
                                var committed = disk[id];
                                // Apply only edits made during the write, preserving entries merged from disk.
                                var updated = Merge(committed, new(change.Value, current.Value));
                                _dirty[id] = new(committed, updated);
                            }
                        }
                    }
                    foreach (var (id, change) in _dirty)
                        disk[id] = Merge(disk.GetValueOrDefault(id), change);
                    Publish(disk);
                    _initialReadCompleted = true;
                }
                return true;
            }
            finally
            {
                _fileMutex.ReleaseMutex();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _pluginLog.Warning("Failed to synchronize submarine data ({0}). Will retry.", ex.GetType().Name);
            return false;
        }
    }

    private Dictionary<ulong, CharacterSubmarines> ReadCacheFromDisk()
    {
        try
        {
            byte[]? bytes = null;
            string json;
            if (_readFile != null)
                json = _readFile(_storagePath);
            else
            {
                using var file = new FileStream(_storagePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1);
                bytes = ReadSnapshot(file, _lastRead?.Bytes);
                if (_lastRead is { } last && ReferenceEquals(bytes, last.Bytes))
                    return new(last.Characters);

                // Our files start with '{' in UTF-8. Preserve BOM detection for other encodings.
                if (bytes is [(byte)'{', ..])
                    json = Encoding.UTF8.GetString(bytes);
                else
                {
                    // The file stream is unbuffered, so read large files in larger chunks.
                    using var reader = bytes == null
                        ? new StreamReader(file, bufferSize: 8192)
                        : new StreamReader(new MemoryStream(bytes));
                    json = reader.ReadToEnd();
                }
            }

            var result = JsonSerializer.Deserialize<Dictionary<ulong, CharacterSubmarines>>(json)
                ?? throw new JsonException("Missing character dictionary.");
            foreach (var (id, character) in result)
            {
                if (!IsValidRoster(character))
                    throw new JsonException("Invalid submarine roster.");
                result[id] = character with
                {
                    Submarines = Array.AsReadOnly(character.Submarines.Select(sub => sub.ReturnTime <= DateTime.UnixEpoch
                        ? sub with { Status = SubmarineStatus.Unknown } : sub).ToArray()),
                };
            }
            // Synchronization mutates its dictionary when merging pending and local changes.
            _lastRead = bytes == null ? null : (bytes, new(result));
            return result;
        }
        catch (FileNotFoundException)
        {
            _lastRead = null;
            return new();
        }
        catch (DirectoryNotFoundException)
        {
            _lastRead = null;
            return new();
        }
        catch (JsonException)
        {
            _lastRead = null;
            Quarantine(_storagePath);
            _pluginLog.Warning("Quarantined corrupt submarine data.");
            return new();
        }
    }

    private static byte[]? ReadSnapshot(FileStream file, byte[]? previous)
    {
        const int maxSnapshotBytes = 1024 * 1024;
        if (!file.CanSeek) return null;
        var length = file.Length;
        if (length > maxSnapshotBytes) return null;

        // Request one extra byte to prove EOF. Fall back to the normal reader if the size changed.
        var request = (int)length + 1;
        var buffer = ArrayPool<byte>.Shared.Rent(request);
        try
        {
            var count = file.ReadAtLeast(buffer.AsSpan(0, request), request, throwOnEndOfStream: false);
            if (count != length)
            {
                file.Position = 0;
                return null;
            }
            var contents = buffer.AsSpan(0, count);
            return previous != null && contents.SequenceEqual(previous) ? previous : contents.ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private void PreservePendingChanges()
    {
        var path = $"{_storagePath}.pending.{Guid.NewGuid():N}.json";
        try
        {
            WriteAtomically(_dirty, path, File.Move);
            _pluginLog.Warning("Preserved pending submarine changes for recovery.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _pluginLog.Error("Could not save pending submarine changes ({0}).", ex.GetType().Name);
        }
    }

    private List<string> MergePendingFiles(Dictionary<ulong, CharacterSubmarines> disk)
    {
        var directory = Path.GetDirectoryName(_storagePath)!;
        var recovered = new List<string>();
        if (!Directory.Exists(directory)) return recovered;

        var pattern = $"{Path.GetFileName(_storagePath)}.pending.*.json";
        foreach (var file in Directory.EnumerateFiles(directory, pattern))
        {
            Dictionary<ulong, DirtyCharacter> changes;
            try
            {
                changes = JsonSerializer.Deserialize<Dictionary<ulong, DirtyCharacter>>(File.ReadAllText(file))
                    ?? throw new JsonException("Missing pending changes.");
                if (changes.Values.Any(change => change?.Value == null
                    || !IsValidRoster(change.Value) || change.Baseline is { } baseline && !IsValidRoster(baseline)))
                    throw new JsonException("Invalid pending submarine data.");
            }
            catch (JsonException)
            {
                Quarantine(file);
                _pluginLog.Warning("Quarantined corrupt pending submarine data.");
                continue;
            }

            foreach (var (id, change) in changes)
                disk[id] = Merge(disk.GetValueOrDefault(id), change);
            recovered.Add(file);
        }
        return recovered;
    }

    private void DeletePendingFile(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _pluginLog.Warning("Could not remove recovered submarine data ({0}). Will retry.", ex.GetType().Name);
        }
    }

    private static void Quarantine(string file) =>
        File.Move(file, $"{file}.corrupt.{DateTime.UtcNow:yyyyMMddHHmmss}.{Guid.NewGuid():N}.bak");

    private static bool IsValidRoster(CharacterSubmarines? character) =>
        character?.Submarines != null && character.Submarines.All(sub => !string.IsNullOrWhiteSpace(sub?.Name))
        && character.Submarines.Select(Key).Distinct().Count() == character.Submarines.Count;

    private static CharacterSubmarines Merge(CharacterSubmarines? disk, DirtyCharacter change)
    {
        var local = change.Value;
        if (disk == null)
            return local with { Submarines = Array.AsReadOnly(local.Submarines.ToArray()) };

        var baseline = change.Baseline?.Submarines.ToDictionary(Key) ?? new();
        var merged = disk.Submarines.ToDictionary(Key);
        var localRosterIsNewer = local.RosterObservedAtUtc > disk.RosterObservedAtUtc;
        if (localRosterIsNewer)
        {
            var localKeys = local.Submarines.Select(Key).ToHashSet();
            foreach (var key in baseline.Keys)
            {
                if (!localKeys.Contains(key) && merged.TryGetValue(key, out var saved)
                    && saved.ObservedAtUtc <= local.RosterObservedAtUtc)
                    merged.Remove(key);
            }
        }

        foreach (var sub in local.Submarines)
        {
            var key = Key(sub);
            if (baseline.TryGetValue(key, out var previous) && sub == previous) continue;
            if (merged.TryGetValue(key, out var saved))
            {
                if (sub.ObservedAtUtc > saved.ObservedAtUtc)
                    merged[key] = sub with { LastNotifiedReturnTime = Max(sub.LastNotifiedReturnTime, saved.LastNotifiedReturnTime) };
                else if (sub.LastNotifiedReturnTime > saved.LastNotifiedReturnTime)
                    merged[key] = saved with { LastNotifiedReturnTime = sub.LastNotifiedReturnTime };
            }
            else if (localRosterIsNewer || sub.ObservedAtUtc > disk.RosterObservedAtUtc)
            {
                merged[key] = sub;
            }
        }

        return disk with
        {
            CharacterName = localRosterIsNewer ? local.CharacterName : disk.CharacterName,
            RosterObservedAtUtc = Max(disk.RosterObservedAtUtc, local.RosterObservedAtUtc),
            Submarines = Array.AsReadOnly(merged.Values.ToArray()),
        };
    }

    private void Publish(Dictionary<ulong, CharacterSubmarines> snapshot)
    {
        if (snapshot.Count == _cache.Count && snapshot.All(pair => _cache.TryGetValue(pair.Key, out var current)
            && pair.Value.CharacterName == current.CharacterName && pair.Value.RosterObservedAtUtc == current.RosterObservedAtUtc
            && pair.Value.Submarines.SequenceEqual(current.Submarines))) return;
        _cache = new ReadOnlyDictionary<ulong, CharacterSubmarines>(snapshot);
    }

    private static (string, DateTime) Key(SubmarineData submarine) => (submarine.Name, submarine.RegisterTime);
    private static DateTime Max(DateTime first, DateTime second) => first >= second ? first : second;
    private static bool SameObservation(SubmarineData first, SubmarineData second) =>
        first == second with { ObservedAtUtc = first.ObservedAtUtc };

    private void WriteCacheToDisk(Dictionary<ulong, CharacterSubmarines> cache) =>
        WriteAtomically(cache, _storagePath, _replaceFile);

    private void WriteAtomically<T>(T data, string destination, Action<string, string> replace)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.WriteAllText(_tempStoragePath, JsonSerializer.Serialize(data, JsonOptions));
            replace(_tempStoragePath, destination);
        }
        finally
        {
            if (File.Exists(_tempStoragePath)) File.Delete(_tempStoragePath);
        }
    }

    private bool TryAcquireFileLock()
    {
        try
        {
            return _fileMutex.WaitOne(TimeSpan.FromMilliseconds(50));
        }
        catch (AbandonedMutexException)
        {
            _pluginLog.Warning("Recovered an abandoned submarine storage file lock.");
            return true;
        }
    }

    private sealed record DirtyCharacter(CharacterSubmarines? Baseline, CharacterSubmarines Value);
}
