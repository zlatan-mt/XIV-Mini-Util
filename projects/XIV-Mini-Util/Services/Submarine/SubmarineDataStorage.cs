// Path: projects/XIV-Mini-Util/Services/SubmarineDataStorage.cs
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using XivMiniUtil.Models.Submarine;

namespace XivMiniUtil.Services.Submarine;

public sealed class SubmarineDataStorage : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    private readonly string _storagePath;
    private readonly string _tempStoragePath;
    private readonly IPluginLog _pluginLog;
    private readonly object _lock = new();
    private readonly Mutex _fileMutex;

    private Dictionary<ulong, CharacterSubmarines> _cache = new();
    private readonly Dictionary<ulong, CharacterSubmarines> _dirty = new();
    private DateTime _firstDirtyTime = DateTime.MaxValue;
    private DateTime _lastDirtyTime;
    private DateTime _nextDiskCheck;
    private DateTime? _lastLoadedWriteTimeUtc;
    private Task _diskWork = Task.CompletedTask;
    private bool _readFailed;
    private volatile bool _initialReadCompleted;
    private bool _saveRequested;
    private bool _disposed;

    private static readonly TimeSpan SaveDebounce = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxSaveDelay = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DiskCheckInterval = TimeSpan.FromSeconds(5);

    public SubmarineDataStorage(IDalamudPluginInterface pluginInterface, IPluginLog pluginLog)
    {
        _pluginLog = pluginLog;
        _storagePath = Path.Combine(pluginInterface.ConfigDirectory.FullName, "submarine_data.json");
        _tempStoragePath = $"{_storagePath}.{Environment.ProcessId}.tmp";
        _fileMutex = new Mutex(false, BuildMutexName(_storagePath));
        CheckAndSaveIfNeeded();
    }

    internal bool HasLoadedData => _initialReadCompleted;

    public void Dispose()
    {
        Task pending;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            pending = _diskWork;
        }

        try
        {
            pending.Wait(TimeSpan.FromMilliseconds(500));
        }
        catch (Exception ex)
        {
            _pluginLog.Debug(ex, "Pending submarine disk work failed during dispose.");
        }

        try
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                if (SynchronizeDisk(save: true)) break;
                Thread.Sleep(50);
            }
        }
        finally
        {
            _fileMutex.Dispose();
        }
    }

    public void Save()
    {
        lock (_lock)
        {
            if (_dirty.Count == 0) return;
            _saveRequested = true;
            _nextDiskCheck = DateTime.MinValue;
            ScheduleDiskWork(DateTime.UtcNow);
        }
    }

    public void Update(ulong contentId, string characterName, List<SubmarineData> submarines)
    {
        if (submarines.Count == 0) return;

        lock (_lock)
        {
            if (_cache.TryGetValue(contentId, out var existing)
                && existing.CharacterName == characterName
                && existing.Submarines.Count == submarines.Count
                && existing.Submarines.Zip(submarines).All(pair => SameSubmarine(pair.First, pair.Second)))
            {
                return;
            }

            SetDirty(contentId, new CharacterSubmarines
            {
                CharacterName = characterName,
                Submarines = submarines.Select(CloneSubmarineData).ToList(),
            });
        }
    }

    public void UpdateSubmarine(ulong contentId, SubmarineData updatedSubmarine)
    {
        lock (_lock)
        {
            if (!_cache.TryGetValue(contentId, out var existing)) return;
            var index = existing.Submarines.FindIndex(submarine => submarine.Name == updatedSubmarine.Name);
            if (index < 0 || SameSubmarine(existing.Submarines[index], updatedSubmarine)) return;

            var updated = CloneCharacterSubmarines(existing);
            updated.Submarines[index] = CloneSubmarineData(updatedSubmarine);
            SetDirty(contentId, updated);
        }
    }

    public IReadOnlyDictionary<ulong, CharacterSubmarines> GetAll()
    {
        CheckAndSaveIfNeeded();
        lock (_lock)
        {
            return CloneCache(_cache);
        }
    }

    public CharacterSubmarines? Get(ulong contentId)
    {
        lock (_lock)
        {
            return _cache.TryGetValue(contentId, out var charInfo)
                ? CloneCharacterSubmarines(charInfo)
                : null;
        }
    }

    public void CheckAndSaveIfNeeded()
    {
        lock (_lock)
        {
            ScheduleDiskWork(DateTime.UtcNow);
        }
    }

    // Only the worker touches the filesystem. The frame thread uses the in-memory copy.
    private void ScheduleDiskWork(DateTime now)
    {
        if (_disposed || !_diskWork.IsCompleted || now < _nextDiskCheck) return;

        var save = _dirty.Count > 0 && (_saveRequested
            || now - _lastDirtyTime >= SaveDebounce
            || now - _firstDirtyTime >= MaxSaveDelay);
        _saveRequested = false;
        _nextDiskCheck = now.Add(DiskCheckInterval);
        _diskWork = Task.Run(() =>
        {
            if (!SynchronizeDisk(save))
            {
                lock (_lock)
                {
                    _saveRequested |= save;
                    _nextDiskCheck = DateTime.UtcNow.Add(DiskCheckInterval);
                }
            }
        });
    }

    private bool SynchronizeDisk(bool save)
    {
        try
        {
            using var fileLock = AcquireFileLock();
            var writeTime = GetStorageWriteTimeUtc();
            if (!save && !_readFailed && writeTime == _lastLoadedWriteTimeUtc) return true;

            Dictionary<ulong, CharacterSubmarines> merged;
            try
            {
                merged = ReadCacheFromDisk();
                _readFailed = false;
                _lastLoadedWriteTimeUtc = writeTime;
            }
            catch (Exception ex)
            {
                if (!_readFailed)
                {
                    _pluginLog.Warning(ex, "Failed to read submarine data. Saving is suspended until the file can be read.");
                }
                _readFailed = true;
                _initialReadCompleted = true;
                return true;
            }

            Dictionary<ulong, CharacterSubmarines> pending;
            lock (_lock)
            {
                pending = new(_dirty);
            }

            foreach (var entry in pending)
            {
                merged[entry.Key] = entry.Value;
            }

            if (save && pending.Count != 0)
            {
                WriteCacheToDiskUnsafe(merged);
            }

            lock (_lock)
            {
                if (save)
                {
                    foreach (var entry in pending)
                    {
                        if (ReferenceEquals(_dirty.GetValueOrDefault(entry.Key), entry.Value))
                        {
                            _dirty.Remove(entry.Key);
                        }
                    }
                    if (_dirty.Count == 0) _firstDirtyTime = DateTime.MaxValue;
                }

                foreach (var entry in _dirty)
                {
                    merged[entry.Key] = entry.Value;
                }

                _cache = merged;
                _initialReadCompleted = true;
            }

            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
        catch (Exception ex)
        {
            _pluginLog.Warning(ex, "Failed to synchronize submarine data. Keeping the in-memory cache.");
            return true;
        }
    }

    private Dictionary<ulong, CharacterSubmarines> ReadCacheFromDisk()
    {
        string json;
        try
        {
            json = File.ReadAllText(_storagePath);
        }
        catch (FileNotFoundException)
        {
            return new();
        }
        catch (DirectoryNotFoundException)
        {
            return new();
        }

        var data = JsonSerializer.Deserialize<Dictionary<ulong, CharacterSubmarines>>(json)
            ?? throw new JsonException("The submarine data must contain a character dictionary.");
        return CloneCache(data);
    }

    private void SetDirty(ulong contentId, CharacterSubmarines character)
    {
        _cache[contentId] = character;
        _dirty[contentId] = character;
        _lastDirtyTime = DateTime.UtcNow;
        if (_firstDirtyTime == DateTime.MaxValue) _firstDirtyTime = _lastDirtyTime;
    }

    private static bool SameSubmarine(SubmarineData left, SubmarineData right)
    {
        return left.Name == right.Name
            && left.Rank == right.Rank
            && left.ReturnTime == right.ReturnTime
            && left.RegisterTime == right.RegisterTime
            && left.LastNotifiedReturnTime == right.LastNotifiedReturnTime
            && left.Status == right.Status;
    }

    private void WriteCacheToDiskUnsafe(Dictionary<ulong, CharacterSubmarines> cache)
    {
        try
        {
            var json = JsonSerializer.Serialize(cache, JsonOptions);
            File.WriteAllText(_tempStoragePath, json);
            File.Move(_tempStoragePath, _storagePath, true);
            _lastLoadedWriteTimeUtc = GetStorageWriteTimeUtc();
        }
        finally
        {
            if (File.Exists(_tempStoragePath))
            {
                File.Delete(_tempStoragePath);
            }
        }
    }

    private IDisposable AcquireFileLock()
    {
        try
        {
            if (!_fileMutex.WaitOne(TimeSpan.FromMilliseconds(50)))
            {
                throw new TimeoutException("Timed out while waiting for the submarine storage file lock.");
            }
        }
        catch (AbandonedMutexException)
        {
            _pluginLog.Warning("Recovered an abandoned submarine storage file lock.");
        }

        return new MutexScope(_fileMutex);
    }

    private static string BuildMutexName(string storagePath)
    {
        var pathBytes = Encoding.UTF8.GetBytes(storagePath.ToLowerInvariant());
        var hash = Convert.ToHexString(SHA256.HashData(pathBytes));
        return $"Local\\XivMiniUtil.SubmarineStorage.{hash}";
    }

    private DateTime GetStorageWriteTimeUtc()
    {
        return File.Exists(_storagePath)
            ? File.GetLastWriteTimeUtc(_storagePath)
            : DateTime.MinValue;
    }

    private static Dictionary<ulong, CharacterSubmarines> CloneCache(Dictionary<ulong, CharacterSubmarines> source)
    {
        return source.ToDictionary(pair => pair.Key, pair => CloneCharacterSubmarines(pair.Value));
    }

    private static CharacterSubmarines CloneCharacterSubmarines(CharacterSubmarines source)
    {
        return new CharacterSubmarines
        {
            CharacterName = source.CharacterName,
            Submarines = source.Submarines.Select(CloneSubmarineData).ToList(),
        };
    }

    private static SubmarineData CloneSubmarineData(SubmarineData source)
    {
        return new SubmarineData
        {
            Name = source.Name,
            Rank = source.Rank,
            ReturnTime = source.ReturnTime,
            RegisterTime = source.RegisterTime,
            LastNotifiedReturnTime = source.LastNotifiedReturnTime,
            Status = source.ReturnTime <= DateTime.UnixEpoch ? SubmarineStatus.Unknown : source.Status,
        };
    }

    private sealed class MutexScope : IDisposable
    {
        private readonly Mutex _mutex;
        private bool _disposed;

        public MutexScope(Mutex mutex)
        {
            _mutex = mutex;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _mutex.ReleaseMutex();
            _disposed = true;
        }
    }
}
