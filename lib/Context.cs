// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

namespace ContentAuthenticity;

/// <summary>
/// Managed wrapper around the native <see cref="C2paContext"/> object.
/// </summary>
/// <remarks>
/// A context owns the callbacks (signer, progress, HTTP resolver) registered by the
/// <see cref="ContextBuilder"/> that built it. Every <see cref="Reader"/> or <see cref="Builder"/>
/// created from the context holds a lease, so those callbacks stay alive until the context and
/// all of its readers and builders are disposed, in any order.
/// </remarks>
public sealed class Context : IDisposable
{
    private unsafe C2paContext* context;
    private readonly GCHandleCollection handles = new();
    private readonly ContextState state;
    private readonly Lock gate = new();
    private int leases = 1;

    internal unsafe Context(C2paContext* instance, GCHandleCollection handles, ContextState state)
    {
        context = instance;
        this.handles.Transfer(handles);
        this.state = state;
    }

    /// <summary>
    /// Creates a new context with default settings.
    /// </summary>
    public Context()
    {
        using var builder = new ContextBuilder();
        unsafe
        {
            context = builder.BuildNative(handles, out state);
        }
    }

    internal unsafe bool IsDisposed => context == null;

    internal ContextState State => state;

    public static unsafe implicit operator C2paContext*(Context context)
    {
        ObjectDisposedException.ThrowIf(context.IsDisposed, context);
        return context.context;
    }

    /// <summary>
    /// Gets whether <see cref="Cancel"/> has been called.
    /// </summary>
    public bool IsCancellationRequested => state.IsCancellationRequested;

    /// <summary>
    /// Cancels every reader and builder operation that is running on this context, or that later starts on it.
    /// </summary>
    /// <remarks>
    /// This applies to the operations that accept a <see cref="CancellationToken"/>, which are all the operations
    /// that read, verify, hash, sign or archive. Running operations throw <see cref="OperationCanceledException"/>
    /// at their next checkpoint, and later ones throw it before they start. Other members, such as
    /// <see cref="Builder.WithDefinition(string)"/> or <see cref="Reader.Json"/>, keep working. The native SDK can't
    /// reset a canceled context, so create a new one to continue. To cancel a single operation without affecting
    /// others that share the context, pass a <see cref="CancellationToken"/> to that operation instead.
    /// </remarks>
    public void Cancel()
    {
        unsafe
        {
            var ctx = (C2paContext*)this;
            state.Cancel();
            var ret = C2paBindings.context_cancel(ctx);
            if (ret != 0)
                C2pa.CheckError();
        }
    }

    /// <summary>
    /// Keeps the callbacks owned by this context alive for a reader or builder.
    /// Each call must be balanced by <see cref="ReleaseLease"/>.
    /// </summary>
    internal void AcquireLease()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            leases++;
        }
    }

    internal void ReleaseLease()
    {
        lock (gate)
        {
            if (leases == 0 || --leases > 0)
                return;
            handles.Dispose();
        }
    }

    public void Dispose()
    {
        unsafe
        {
            lock (gate)
            {
                if (IsDisposed)
                    return;
                C2paBindings.free(context);
                context = null;
            }
        }

        ReleaseLease();
    }
}