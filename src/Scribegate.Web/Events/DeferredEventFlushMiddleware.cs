using Scribegate.Core.Events;

namespace Scribegate.Web.Events;

/// <summary>
/// Request-terminal safety net that drains the buffered deferred-event queue
/// after an endpoint has run.
/// </summary>
/// <remarks>
/// Deferred handlers (webhooks, notifications) are buffered in
/// <see cref="IDomainEventScope"/> to fire after the request's writes commit. The
/// EF <c>DomainEventSaveChangesInterceptor</c> flushes them on <c>SaveChanges</c>,
/// but only catches events published <em>before</em> that save. Every write path
/// except the explicit-transaction proposal merge publishes <em>after</em> its
/// stores have already saved (and the immediate audit handler's own save fires
/// before the deferred events are even enqueued), so the interceptor always sees
/// an empty queue and the deferred handlers were silently dropped.
///
/// Flushing here — after the endpoint completes, outside any explicit
/// transaction — makes correctness independent of publish/save ordering. Rules
/// that keep it safe:
/// <list type="bullet">
/// <item>Runs only when the pipeline did not throw: a handler that threw (e.g. a
/// rolled-back <c>ScribegateTransaction</c> re-raising) skips the flush, so events
/// for failed work are never emitted.</item>
/// <item><c>ExplicitTransactionDepth &gt; 0</c> means a <c>ScribegateTransaction</c>
/// still owns the flush (its <c>CommitAsync</c> does it after the real commit), so
/// this defers to it.</item>
/// <item><c>FlushDeferredAsync</c> snapshots-and-clears, so this is a no-op for
/// reads and for paths the interceptor or a transaction already drained.</item>
/// </list>
/// A detached <see cref="CancellationToken"/> is used deliberately: the writes
/// have already committed, so a client disconnect must not drop the post-commit
/// notifications and webhook enqueues.
/// </remarks>
public sealed class DeferredEventFlushMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IDomainEventScope scope)
    {
        await next(context);

        if (scope.ExplicitTransactionDepth == 0)
            await scope.FlushDeferredAsync(CancellationToken.None);
    }
}
