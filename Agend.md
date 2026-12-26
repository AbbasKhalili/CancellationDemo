# Cancellation Token Architecture - Detailed Notes

This file explains the ideas behind the `CancellationDemo` project and the
client examples in `docs/cancellation-guide.md`. It shows how to use cancellation
tokens in a professional way.

## 1. What a cancellation token is

A `CancellationToken` is a small object that says "please stop". It is a signal,
not a command.

- It cannot kill a thread or stop code by force.
- Code stops only when it checks the token or gives the token to a call that
  checks it (for example `Task.Delay`, `DbContext.SaveChangesAsync`,
  `HttpClient.SendAsync`, `Stream.ReadAsync`).
- A `CancellationTokenSource` creates the token and keeps the control to
  cancel it. Call `source.Cancel()` or `source.CancelAfter(time)`.
- One source produces one token. Many methods can read the same token.

The token has two useful facts:

| Fact | How to read it | What it means |
| --- | --- | --- |
| `IsCancellationRequested` | Property | True after cancel was called. Work should stop soon. |
| The token is cancelled | `ThrowIfCancellationRequested()` or a thrown `OperationCanceledException` | The work stopped. |

Use the exception form in async code. It lets each async API stop the wait at
once. Use the bool form in CPU loops and in checks before side effects.

## 2. Why the server needs it

A public API can get many slow requests. A client can close its connection at
any time: the user closes the app, changes the screen, or loses the network.
Without a token, the server keeps working for that lost client. That wastes CPU,
memory, database connections and money.

With a token, the server stops the work when the caller goes away. It also
sets its own time limit, so one slow job cannot hold a thread forever.

## 3. The request life cycle in this project

```
Client                ASP.NET Core              JobsController            WorkService
  |  GET /api/jobs/42     |                          |                         |
  |---------------------->|                          |                         |
  |                       | RequestAborted token     |                         |
  |                       |------------------------->|                         |
  |                       |                          | linked token (request   |
  |                       |                          | + budgetMs)             |
  |                       |                          |------------------------>|
  |                       |                          |     Task.Delay(ct)      |
  |  (connection closes)  |                          |                         |
  |---- X --------------->| RequestAborted.Cancel()  |                         |
  |                       |                          | linked token cancels    |
  |                       |                          |<---- OperationCanceled -|
  |                       |                          | when (ct.IsCancelled)   |
  |                       |                          | return EmptyResult      |
```

The token in the controller action is not created by your code. ASP.NET Core
binds the `CancellationToken` parameter to `HttpContext.RequestAborted`. That
token is cancelled when Kestrel sees that the client closed the connection.

## 4. Two cancel causes, two answers

The controller links the request token with a server budget:

```csharp
using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
timeoutCts.CancelAfter(budgetMs);
```

The linked token is cancelled by the first of the two events:

| Event | Request token is cancelled? | Who waits for an answer? | Answer |
| --- | --- | --- | --- |
| Client closed the connection | Yes | Nobody | Stop work, write nothing |
| Budget ended | No | The client | 504 Gateway Timeout |

The two `catch (OperationCanceledException)` blocks tell them apart. The
`when (cancellationToken.IsCancellationRequested)` filter checks the original
request token, not the linked one.

Points that often go wrong:

- Catching `OperationCanceledException` and returning 500. A cancel is not a
  server fault. Do not log it as an error.
- Catching `OperationCanceledException` without a filter. Then a budget timeout
  looks the same as a client abort, and the client gets no 504.
- Forgetting `using` on the `CancellationTokenSource`. It holds a timer. Dispose it.
- Adding `CancelAfter` on the request token itself. You cannot cancel another
  component's source. Always make a linked source.

## 5. Layering rules

Professional code passes the token down through each layer. It does not hide it.

1. **Controller / endpoint**: receive the token. It is `RequestAborted`. Do not
   start background work that uses this token after the response ends.
2. **Application service**: take `CancellationToken cancellationToken` as the
   last parameter. Pass it to each call it makes. Set budgets for outbound
   calls with a linked token.
3. **Data layer**: pass the token to EF Core (`ToListAsync(ct)`,
   `SaveChangesAsync(ct)`, `ExecuteUpdateAsync(ct)`), Dapper
   (`CommandDefinition` with `cancellationToken`), or raw ADO.NET
   (`ExecuteReaderAsync(ct)`).
4. **Outbound HTTP**: pass the token to `HttpClient.SendAsync(request, ct)`.
   Link it with your own timeout and with the caller's token.
5. **File / stream work**: pass the token to `CopyToAsync(ct)`,
   `ReadAsync(ct)`, and check it in loops. Cancel a response stream with
   `RequestAborted`.

More rules:

- Do not store a request token in a field of a singleton or a static class.
  It belongs to one request and becomes useless after it.
- Use `CancellationToken cancellationToken = default` for optional public APIs,
  but never pass `CancellationToken.None` inside a request path.
- In `IAsyncEnumerable<T>` methods, mark the parameter with
  `[EnumeratorCancellation]`. Then `WithCancellation(token)` from the caller
  reaches the method. In ASP.NET Core, the JSON output formatter passes
  `RequestAborted` to the enumerable.
- In CPU loops, call `cancellationToken.ThrowIfCancellationRequested()` often
  enough (for example once per item), not once per million items.

## 6. Side effects and partial work

Cancellation is cooperative and it is not a rollback.

- If the job already saved data, then the token fires, the save stays saved.
- Check the token **before** a side effect (save, send email, charge a card).
  Do not check it after.
- For multi-step writes, use a database transaction. Dispose of the transaction
  on cancel so it rolls back. If the commit already ran, the commit stays.
- If the write is not safe to repeat (for example, a payment), do not cancel it
  from the client side. Use an idempotency key so a retry after a timeout is
  safe.
- Long jobs that must survive a disconnect (reports, imports) should not depend
  on `RequestAborted`. Save them as a background job, return 202 with a job id,
  and let the client poll or listen. Use the worker's shutdown token
  (`IHostApplicationLifetime.ApplicationStopping`) for those.

## 7. Timeouts on the server

A request can have more than one time limit:

| Limit | Where it lives | What happens |
| --- | --- | --- |
| Client time limit | Client code (AbortController, RxJS `timeout`, URLSession timeout) | Client closes the connection. Server sees `RequestAborted`. |
| Per-operation budget | Service or controller linked token | Returns 504 or a domain error. |
| Whole-request limit | ASP.NET Core request timeouts middleware (`AddRequestTimeouts` + `[RequestTimeout]`) | Returns 504 and cancels the request token. |
| Server shutdown | `ApplicationStopping` token | In-flight requests get time to stop, then the host exits. |

Pick numbers from your service goals. For example: client 10 s, gateway 8 s,
this API 5 s, database call 2 s. Each inner limit must be shorter than its
caller's limit, so the inner layer answers first and the error is clear.

## 8. Background workers and hosted services

- Use the `stoppingToken` given to `ExecuteAsync` in `BackgroundService`. It
  fires on a graceful shutdown.
- A worker that loops should pass that token to its waits and its work.
- A worker that starts work for a disconnected client should use its own token,
  not the request token.
- On shutdown, ASP.NET Core waits for `ShutdownTimeout` (default 30 s), then
  stops. Keep shutdown work under that time.

## 9. Other .NET APIs that take a token

| API | Example |
| --- | --- |
| EF Core | `await db.Jobs.ToListAsync(ct)`, `await db.SaveChangesAsync(ct)` |
| Dapper | `await conn.QueryAsync<Job>(new CommandDefinition(sql, parameters, cancellationToken: ct))` |
| `HttpClient` | `await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)` |
| `Stream` | `await stream.CopyToAsync(target, ct)` |
| Channels | `await channel.Reader.ReadAsync(ct)`, `channel.Writer.WriteAsync(item, ct)` |
| Parallel | `Parallel.ForEachAsync(items, ct, async (item, token) => ...)` |
| `Task` | `await Task.WhenAll(...)` does not cancel siblings by itself. Cancel a shared linked source when one task fails. |
| gRPC server | `ServerCallContext.CancellationToken` |
| gRPC client | Pass `CancellationToken` to unary/server-stream calls; use `call.CancellationToken` on streams |
| SignalR hub | `Context.ConnectionAborted` |
| Minimal API | The handler parameter `CancellationToken` binds to `RequestAborted` |

## 10. gRPC, SignalR, and message queues

- **gRPC**: cancellation is part of the protocol. When a client cancels a call,
  the server's `ServerCallContext.CancellationToken` fires. Pass it to your
  services the same way as `RequestAborted`.
- **SignalR**: a hub method has `Context.ConnectionAborted`. When the connection
  drops, that token fires. Long hub methods should pass it down.
- **Message queues** (for example RabbitMQ or Azure Service Bus): the token is
  the worker's shutdown token or a per-message deadline. Do not link it to a
  client request, because the request is already gone when the consumer runs.
  Acknowledge or reject the message based on whether the work finished, not on
  whether the token fired mid-processing.
- **Outbox / job tables**: mark a job as cancelled or failed after a token
  fires, so another worker does not retry it by mistake.

## 11. Logging, errors, and metrics

- Log a client abort at `Information` or `Debug`, with the job id and elapsed
  time. Do not log it at `Error`. Aborts are normal traffic.
- Log a budget timeout at `Warning`, because a slow dependency may need a fix.
- Count both events in metrics (for example, `jobs.aborted`,
  `jobs.timed_out`) with tags for endpoint and cause.
- Give clients a stable error body for 504, for example
  `{ "error": "timeout", "jobId": "...", "message": "..." }`.
- Do not return stack traces or exception text for a cancel.
- In batch jobs, return counts: done, cancelled, failed.

## 12. Testing cancellation

No test project exists in this solution yet. Add one when you want to lock in
the behavior (for example, an xUnit project with `WebApplicationFactory`).
Cases worth testing:

1. A normal call returns 200 and the expected body.
2. A budget shorter than the work returns 504 with the error body.
3. Passing a cancelled token to the service throws `OperationCanceledException`.
4. A service that uses the token does not finish its side effect after cancel.
5. A stream stops early when the reader stops reading.
6. For unit tests, a helper like `TimeProvider` (in .NET 8+) lets you test time
   limits without real waits.

## 13. Client summary matrix

| Client | How to cancel one request | How to set a time limit | What happens on cancel |
| --- | --- | --- | --- |
| Angular | Unsubscribe the `Subscription`, or `switchMap` to a new request | RxJS `timeout(ms)` | Error with `TimeoutError`; connection closed |
| React (fetch) | `AbortController.abort()` | `AbortSignal.timeout(ms)` or own controller + `setTimeout` | `DOMException` with name `AbortError` |
| React (axios) | `AbortController.abort()` | `timeout` option or signal | `CanceledError` |
| iOS (URLSession) | `task.cancel()` | `URLRequest.timeoutInterval` | Error `NSURLErrorCancelled` (`URLError.Code.cancelled`) |
| iOS (async/await) | `Task.cancel()` | `URLRequest.timeoutInterval` | `CancellationError` or `URLError(.cancelled)` |
| Android (OkHttp / Retrofit `Call`) | `call.cancel()` | `OkHttpClient` `callTimeout` | `onFailure` with `IOException`; `call.isCanceled()` is true |
| Android (coroutines / Retrofit suspend) | Cancel the job or scope (`viewModelScope` clears itself) | OkHttp client timeout, or `withTimeout(ms)` | `CancellationException` |
| .NET backend (`HttpClient`) | Cancel the linked source | `CancellationTokenSource.CancelAfter` | `OperationCanceledException` (`TaskCanceledException`) |

## 14. Checklist for new endpoints

- [ ] Action or handler takes `CancellationToken`.
- [ ] Token goes down to the service, data layer, and outbound calls.
- [ ] A linked source sets the server budget, and it is disposed.
- [ ] Client abort and budget timeout are handled with separate catch blocks.
- [ ] No `OperationCanceledException` turns into a 500.
- [ ] Side effects come after a token check.
- [ ] Streams pass the token with `[EnumeratorCancellation]`.
- [ ] Logs and metrics separate aborts from timeouts.
- [ ] Client docs in `docs/cancellation-guide.md` match the endpoint limits.

## 15. Files in this project

| File | Role |
| --- | --- |
| `CancellationDemo/Controllers/JobsController.cs` | Takes the request token, links it with the budget, maps the two cancel causes to answers |
| `CancellationDemo/Services/WorkService.cs` | Passes the token to async calls, checks it before side effects, streams with a token |
| `CancellationDemo/Program.cs` | Registers the service |
| `docs/cancellation-guide.md` | Short guide with server rules and client code examples |
| `Agend.md` | This file: detailed notes and checklist |
