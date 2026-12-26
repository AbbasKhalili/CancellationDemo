using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace CancellationDemo.Services;

public interface IWorkService
{
    Task<JobReport> RunAsync(string jobId, CancellationToken cancellationToken);

    IAsyncEnumerable<JobStep> StreamAsync(string jobId, CancellationToken cancellationToken);
}

public record JobReport(string JobId, string Status, int StepsDone, long ElapsedMs);

public record JobStep(string JobId, int Step, string Message);

public sealed class WorkService : IWorkService
{
    private readonly ILogger<WorkService> _logger;

    public WorkService(ILogger<WorkService> logger)
    {
        _logger = logger;
    }

    public async Task<JobReport> RunAsync(string jobId, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        _logger.LogInformation("Job {JobId} started.", jobId);

        // Pass the token to every async call. Task.Delay stands for
        // a database query, a file read, or an HTTP call.
        await Task.Delay(TimeSpan.FromMilliseconds(600), cancellationToken);
        await Task.Delay(TimeSpan.FromMilliseconds(600), cancellationToken);

        // Check the token in CPU work and before side effects such as
        // saving data or sending a message. Do not do that work after a cancel.
        cancellationToken.ThrowIfCancellationRequested();

        _logger.LogInformation("Job {JobId} finished in {ElapsedMs} ms.", jobId, stopwatch.ElapsedMilliseconds);
        return new JobReport(jobId, "done", 2, stopwatch.ElapsedMilliseconds);
    }

    // The token gives the caller a way to stop the stream between items.
    // [EnumeratorCancellation] lets the caller pass the token with WithCancellation.
    public async IAsyncEnumerable<JobStep> StreamAsync(
        string jobId,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        for (var step = 1; step <= 20; step++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
            yield return new JobStep(jobId, step, $"Step {step} done");
        }
    }
}
