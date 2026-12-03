// Path: projects/XIV-Mini-Util/Services/Shop/ShopCacheBuildCoordinator.cs
// Description: Shop cache buildのgeneration・再利用・cancelを管理する
// Reason: sheet構築処理から並行実行のライフサイクルを分離するため

namespace XivMiniUtil.Services.Shop;

internal sealed class ShopCacheBuildCoordinator : IDisposable
{
    private readonly object syncRoot = new();
    private Task? currentTask;
    private CancellationTokenSource? cancellation;

    private int generation;
    private bool disposed;
    private bool retryRequired;

    public int Generation => Volatile.Read(ref generation);

    public bool IsCurrent(int buildGeneration) => buildGeneration == Generation;

    public Task Start(bool rebuild, Func<int, CancellationToken, Task> build, Action? onStarted = null)
    {
        lock (syncRoot)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!rebuild && !retryRequired && currentTask is { IsCanceled: false, IsFaulted: false }
                && cancellation?.IsCancellationRequested != true)
            {
                return currentTask;
            }

            cancellation?.Cancel();
            var source = new CancellationTokenSource();
            cancellation = source;
            retryRequired = false;
            var buildGeneration = ++generation;
            onStarted?.Invoke();
            currentTask = Task.Run(async () =>
            {
                try
                {
                    await build(buildGeneration, source.Token).ConfigureAwait(false);
                }
                catch
                {
                    lock (syncRoot)
                    {
                        if (ReferenceEquals(cancellation, source)) retryRequired = true;
                    }
                    throw;
                }
                finally
                {
                    lock (syncRoot)
                    {
                        if (ReferenceEquals(cancellation, source)) cancellation = null;
                        source.Dispose();
                    }
                }
            });
            _ = currentTask.ContinueWith(
                task => { _ = task.Exception; },
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return currentTask;
        }
    }

    public void Cancel(Action? onCanceled = null)
    {
        lock (syncRoot)
        {
            if (!disposed && cancellation != null)
            {
                generation++;
                retryRequired = true;
                onCanceled?.Invoke();
                cancellation.Cancel();
            }
        }
    }

    public void IfCurrent(int buildGeneration, Action action)
    {
        lock (syncRoot)
        {
            if (!disposed && buildGeneration == generation) action();
        }
    }

    public void Dispose()
    {
        lock (syncRoot)
        {
            disposed = true;
            cancellation?.Cancel();
        }
    }
}
