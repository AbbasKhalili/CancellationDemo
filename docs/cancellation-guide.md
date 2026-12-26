# Cancellation guide

A cancellation token is a signal that says "stop this work". It does not stop
code by force. Each layer must check the token and stop itself.

## 1. Server rules

These rules live in the demo code in this project.

| Rule | Where it is shown |
| --- | --- |
| Take a `CancellationToken` at each layer boundary: controller, service, database, HTTP client. | `JobsController.Run`, `IWorkService.RunAsync` |
| Pass the token to every async call (`Task.Delay`, EF Core, `HttpClient`). | `WorkService.RunAsync` |
| Check the token in CPU work and before side effects. | `cancellationToken.ThrowIfCancellationRequested()` |
| Do not keep a token in a field of a singleton service. Pass it as a parameter. | Constructor takes only `ILogger` |
| Set a server budget with a linked token. | `CancellationTokenSource.CreateLinkedTokenSource` + `CancelAfter` |
| Tell the causes apart: client gone, or budget ended. | Two `catch (OperationCanceledException)` blocks |
| Stop a stream between items. | `WorkService.StreamAsync` + `[EnumeratorCancellation]` |
| Do not turn `OperationCanceledException` into a 500 error. | The two catch blocks return nothing or 504 |

Why a linked token? The request token (`HttpContext.RequestAborted`) fires when
the client closes the connection. The timeout token fires when the budget ends.
The linked token fires on the first of the two. Then the `when` clause on the
catch block tells you which one fired.

- Client gone: there is no one to answer. Stop work, return an empty result.
- Budget ended: the client waits. Answer with 504 (Gateway Timeout).

A cancellation does not undo side effects. If a job already saved data, do not
cancel the save. Check the token before the side effect, not after it.

## 2. What to tell API consumers

HTTP has no "cancel" message. A client cancels a request by closing its
network connection. The server sees that as `RequestAborted`.

Give clients these rules:

1. Cancel is local. The server can only notice that the connection closed.
   The client gets no response body for a cancelled request.
2. The client sets its own time limit. Do not wait for the server budget.
3. The server returns 504 when its own budget ends. Treat 504 as "try again
   later", and retry only when the call is safe to repeat.
4. Do not cancel write calls that are not safe to repeat (for example, a
   payment). Use an idempotency key and let the call finish.
5. Bind a request to the thing that needs it. When a screen closes, a user
   moves to a new page, or a newer search replaces an old search, cancel the
   old request.
6. Streaming responses stop when the client cancels. The server stops the
   loop on the next item.

## 3. Client examples

### Angular

```ts
import { HttpClient } from '@angular/common/http';
import { timeout } from 'rxjs';

// Unsubscribe aborts the HTTP request and closes the connection.
private sub = this.http.get<JobReport>('/api/jobs/42').subscribe(r => { /* ... */ });

ngOnDestroy(): void {
  this.sub.unsubscribe();
}

// With a client-side time limit. timeout() unsubscribes, which aborts.
this.http.get<JobReport>('/api/jobs/42')
  .pipe(timeout(3000))
  .subscribe({
    next: r => { /* ... */ },
    error: e => { /* timeout error */ }
  });

// switchMap cancels the old request when a new search starts.
search$ = new Subject<string>();
results$ = this.search$.pipe(switchMap(q => this.http.get('/api/search', { params: { q } })));
```

### React

```ts
import { useEffect } from 'react';

useEffect(() => {
  const controller = new AbortController();

  (async () => {
    try {
      const res = await fetch(`/api/jobs/${id}`, { signal: controller.signal });
      if (!res.ok) throw new Error(`HTTP ${res.status}`);
      const data = await res.json();
      setData(data);
    } catch (e) {
      if (e instanceof DOMException && e.name === 'AbortError') return; // expected
      setError(String(e));
    }
  })();

  return () => controller.abort(); // cancel when the screen closes or id changes
}, [id]);
```

With axios:

```ts
const controller = new AbortController();
axios.get(`/api/jobs/${id}`, { signal: controller.signal, timeout: 3000 });
// later: controller.abort();
```

### iOS (Swift)

```swift
// URLSession: cancel() closes the connection.
let task = URLSession.shared.dataTask(with: url) { data, response, error in
    if (error is URLError) && (error as? URLError)?.code == .cancelled { return }
    // ...
}
task.resume()
task.cancel()

// async/await: task cancellation cancels URLSession.shared.data(for:)
let task = Task {
    do {
        let (data, _) = try await URLSession.shared.data(from: url)
        try Task.checkCancellation()
        // ...
    } catch is CancellationError {
        return
    } catch {
        // ...
    }
}
task.cancel()
```

Alamofire: keep the `Request` and call `request.cancel()`. In SwiftUI, tie the
task to `.task` so the system cancels it when the view goes away.

### Android (Kotlin)

```kotlin
// OkHttp: cancel() closes the connection.
val call = client.newCall(request)
call.enqueue(object : Callback { /* ... */ })
call.cancel()

// Retrofit with coroutines: cancelling the coroutine cancels the HTTP call.
viewModelScope.launch {
    try {
        val report = api.getJob("42")
        // ...
    } catch (e: CancellationException) {
        throw e // never swallow cancellation
    } catch (e: Exception) {
        // ...
    }
}
// viewModelScope cancels when the ViewModel is cleared. Job.cancel() cancels earlier.
```

With Retrofit `Call<T>`: call `call.cancel()`. With Ktor client: the call is
cancellable inside a coroutine or with `call.cancel()`.

### Another backend (.NET HttpClient)

```csharp
public async Task<JobReport?> GetJobAsync(string id, CancellationToken stoppingToken)
{
    // Link the caller's token to a client-side time limit.
    using var cts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
    cts.CancelAfter(TimeSpan.FromSeconds(3));

    try
    {
        return await _http.GetFromJsonAsync<JobReport>($"/api/jobs/{id}", cts.Token);
    }
    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
    {
        // The caller of this backend stopped. Let it propagate if you want.
        throw;
    }
    catch (OperationCanceledException)
    {
        // Our own time limit ended.
        return null;
    }
}
```

Pass `stoppingToken` from the request (`RequestAborted`) or from the worker's
`IHostApplicationLifetime.ApplicationStopping`, so a shutdown cancels outbound
calls too.

## 4. Try it locally

```bash
dotnet run --project CancellationDemo --launch-profile http
```

```bash
# Normal call: about 1.2 s, returns 200.
curl -i http://localhost:5143/api/jobs/42

# Server budget of 500 ms: returns 504 Gateway Timeout.
curl -i "http://localhost:5143/api/jobs/42?budgetMs=500"

# Client abort: press Ctrl+C during the call. The log shows "Client aborted".
curl -i "http://localhost:5143/api/jobs/42?budgetMs=10000"

# Streaming: press Ctrl+C in the middle. The stream stops.
curl -N http://localhost:5143/api/jobs/42/stream
```
