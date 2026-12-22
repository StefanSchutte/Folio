using Folio.Core.Abstractions;

namespace Folio.Core.Services;

public sealed class BackgroundJobService : IBackgroundJobService
{
    public event EventHandler<JobProgress>? ProgressChanged;

    public async Task<T> RunAsync<T>(
        string title,
        Func<IProgress<double?>, CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default)
    {
        var jobId = Guid.NewGuid().ToString("N");
        var completed = 0;
        var progress = new Progress<double?>(fraction =>
        {
            if (Volatile.Read(ref completed) == 0)
                ProgressChanged?.Invoke(this, new JobProgress(jobId, title, fraction, false, false));
        });

        ProgressChanged?.Invoke(this, new JobProgress(jobId, title, null, false, false));

        try
        {
            var result = await work(progress, cancellationToken);
            Volatile.Write(ref completed, 1);
            ProgressChanged?.Invoke(this, new JobProgress(jobId, title, 1.0, true, false));
            return result;
        }
        catch (OperationCanceledException)
        {
            Volatile.Write(ref completed, 1);
            ProgressChanged?.Invoke(this, new JobProgress(jobId, title, null, true, true));
            throw;
        }
        catch (Exception ex)
        {
            Volatile.Write(ref completed, 1);
            ProgressChanged?.Invoke(this, new JobProgress(jobId, title, null, true, false, ex.Message));
            throw;
        }
    }

    public Task RunAsync(
        string title,
        Func<IProgress<double?>, CancellationToken, Task> work,
        CancellationToken cancellationToken = default)
        => RunAsync<object?>(title, async (p, ct) =>
        {
            await work(p, ct);
            return null;
        }, cancellationToken);
}
