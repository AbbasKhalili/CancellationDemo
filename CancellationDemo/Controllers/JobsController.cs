using CancellationDemo.Services;
using Microsoft.AspNetCore.Mvc;

namespace CancellationDemo.Controllers;

[ApiController]
[Route("api/jobs")]
public class JobsController : ControllerBase
{
    private readonly IWorkService _work;
    private readonly ILogger<JobsController> _logger;

    public JobsController(IWorkService work, ILogger<JobsController> logger)
    {
        _work = work;
        _logger = logger;
    }

    // GET /api/jobs/42?budgetMs=3000
    // The CancellationToken parameter is bound to HttpContext.RequestAborted.
    // The budget is a server-side limit. It protects the server from slow work.
    [HttpGet("{id}")]
    public async Task<IActionResult> Run(
        string id,
        [FromQuery] int budgetMs = 3000,
        CancellationToken cancellationToken = default)
    {
        if (budgetMs <= 0)
        {
            budgetMs = 3000;
        }

        // Linked token: it is cancelled when the client goes away
        // OR when the server budget ends. One token, two causes.
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(budgetMs);

        try
        {
            var report = await _work.RunAsync(id, timeoutCts.Token);
            return Ok(report);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller closed the connection. No response can reach the caller.
            _logger.LogInformation("Client aborted job {JobId}. Work stopped.", id);
            return new EmptyResult();
        }
        catch (OperationCanceledException)
        {
            // The budget ended and the caller is still connected. Tell it with 504.
            _logger.LogWarning("Job {JobId} hit the {BudgetMs} ms budget.", id, budgetMs);
            return StatusCode(StatusCodes.Status504GatewayTimeout, new
            {
                error = "timeout",
                message = $"The job did not finish within {budgetMs} ms.",
                jobId = id
            });
        }
    }

    // GET /api/jobs/42/stream
    // If the client disconnects, the token cancels the loop and the work stops.
    [HttpGet("{id}/stream")]
    public IAsyncEnumerable<JobStep> Stream(string id, CancellationToken cancellationToken)
    {
        return _work.StreamAsync(id, cancellationToken);
    }
}
