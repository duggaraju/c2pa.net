// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using System.Diagnostics.CodeAnalysis;

namespace ContentAuthenticity;

/// <summary>
/// Carries the progress reporter and cancellation token of one native operation to the callbacks it invokes.
/// </summary>
/// <remarks>
/// The native SDK runs progress, stream, signer and HTTP callbacks synchronously on the thread that started the
/// operation, so the current operation is tracked per thread. Concurrent operations on other threads, including
/// operations on the same <see cref="Context"/>, never see each other's token or reporter. Cancellation is polled
/// at native checkpoints and in callbacks, so no token registrations are made.
/// </remarks>
internal sealed class Operation : IDisposable
{
    // The native SDK reports cancellation as "Other: operation cancelled".
    private const string NativeCancellationMessage = "operation cancelled";

    [ThreadStatic]
    private static Operation? current;

    private readonly Operation? previous;
    private readonly ContextState state;
    private readonly IProgress<OperationProgress>? progress;
    private bool disposed;

    private Operation(ContextState state, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        this.state = state;
        this.progress = progress;
        CancellationToken = cancellationToken;
        previous = current;
        current = this;
    }

    public CancellationToken CancellationToken { get; }

    /// <summary>The cancellation token of the operation running on this thread, if any.</summary>
    public static CancellationToken CurrentToken => current?.CancellationToken ?? default;

    private bool IsCancellationRequested => CancellationToken.IsCancellationRequested || state.IsCancellationRequested;

    /// <summary>
    /// Starts an operation on this thread, or throws <see cref="OperationCanceledException"/> without starting it
    /// when <paramref name="cancellationToken"/> or the context is already canceled.
    /// </summary>
    public static Operation Begin(ContextState state, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        ThrowIfCanceled(state, cancellationToken);
        return new Operation(state, progress, cancellationToken);
    }

    /// <summary>
    /// Throws <see cref="OperationCanceledException"/> when <paramref name="cancellationToken"/> or the context is
    /// already canceled.
    /// </summary>
    public static void ThrowIfCanceled(ContextState state, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (state.IsCancellationRequested)
            throw CreateContextCanceledException(null);
    }

    /// <summary>
    /// Throws <see cref="OperationCanceledException"/> if cancellation was requested for the operation running on
    /// this thread. Callbacks use it to stop early, and completed native calls use it because the SDK can recover
    /// from a stop request and still report success.
    /// </summary>
    public static void ThrowIfCurrentCanceled()
    {
        var operation = current;
        if (operation != null && operation.IsCancellationRequested)
            throw operation.CreateCanceledException(null);
    }

    /// <summary>Handles a native progress checkpoint for an operation on the context that owns <paramref name="owner"/>.</summary>
    /// <returns>1 to continue, or 0 to stop the native operation.</returns>
    public static int OnProgress(ContextState owner, C2paProgressPhase phase, uint step, uint total)
    {
        var operation = current;
        // A checkpoint from an operation that wasn't started through this API, or from another context, has no
        // reporter or token. The native cancel flag still stops it when its context is canceled.
        if (operation == null || operation.state != owner)
            return 1;
        return operation.Report(phase, step, total);
    }

    /// <summary>
    /// Converts a native failure caused by a cancellation request into <see cref="OperationCanceledException"/>.
    /// Other failures, including callback failures such as a throwing progress reporter, are left unchanged.
    /// </summary>
    public bool TryGetCanceledException(C2paException exception, [NotNullWhen(true)] out OperationCanceledException? canceled)
    {
        canceled = null;
        if (!IsCancellationRequested)
            return false;

        var cause = exception.InnerException;
        if (cause is OperationCanceledException
            || cause == null && exception.Message.EndsWith(NativeCancellationMessage, StringComparison.OrdinalIgnoreCase))
        {
            canceled = CreateCanceledException(exception);
            return true;
        }
        return false;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        if (current == this)
            current = previous;
    }

    private int Report(C2paProgressPhase phase, uint step, uint total)
    {
        if (IsCancellationRequested)
            return Stop();

        try
        {
            progress?.Report(new OperationProgress(phase, step, total));
        }
        catch (Exception ex)
        {
            // A failing reporter stops the operation; the exception becomes the C2paException's inner exception.
            C2pa.ReportCallbackException(ex);
            return 0;
        }

        return IsCancellationRequested ? Stop() : 1;
    }

    // Records the cancellation as a fatal callback failure, so a native call that recovers from the stop request
    // still fails and releases any reader or builder state it produced.
    private int Stop()
    {
        C2pa.ReportCallbackException(CreateCanceledException(null), "OperationCanceled");
        return 0;
    }

    private OperationCanceledException CreateCanceledException(Exception? innerException)
    {
        return CancellationToken.IsCancellationRequested
            ? new OperationCanceledException("The operation was canceled.", innerException, CancellationToken)
            : CreateContextCanceledException(innerException);
    }

    private static OperationCanceledException CreateContextCanceledException(Exception? innerException)
    {
        return new OperationCanceledException("The operation was canceled because its context was canceled.", innerException);
    }
}

/// <summary>
/// Managed state shared by a native context and the operations that run on it.
/// </summary>
internal sealed class ContextState
{
    private volatile bool cancellationRequested;

    public bool IsCancellationRequested => cancellationRequested;

    public void Cancel() => cancellationRequested = true;
}