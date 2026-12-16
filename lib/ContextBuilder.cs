// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

namespace ContentAuthenticity;

/// <summary>
/// Managed wrapper around the native <see cref="C2paContextBuilder"/> object.
/// Use <see cref="Build"/> to produce an immutable <see cref="Context"/>.
/// </summary>
public sealed class ContextBuilder : IDisposable
{
    private unsafe C2paContextBuilder* builder;
    private GCHandleCollection handles = new();

    internal unsafe ContextBuilder(C2paContextBuilder* instance)
    {
        builder = instance;
    }

    /// <summary>
    /// Creates a new context builder with default settings.
    /// </summary>
    public ContextBuilder()
    {
        unsafe
        {
            var b = C2paBindings.context_builder_new();
            if (b == null)
                C2pa.CheckError();
            builder = b;
        }
    }

    /// <summary>
    /// Sets the settings on the context builder.
    /// </summary>
    public void SetSettings(Settings settings)
    {
        SetSettings(settings.ToJson());
    }

    /// <summary>
    /// Sets settings using serialized data and format (for example, JSON).
    /// </summary>
    public void SetSettings(string settings, string format = "json")
    {
        using var handle = new C2paSettings(settings, format);
        SetSettings(handle);
    }

    /// <summary>
    /// Sets the settings on the context builder from a native settings object.
    /// This overload allows callers to pre-populate settings via
    /// <see cref="C2paSettings.SetValue(string, string)"/>.
    /// </summary>
    public void SetSettings(C2paSettings settings)
    {
        EnsureNotBuilt();
        unsafe
        {
            var ret = C2paBindings.context_builder_set_settings(builder, settings.Handle);
            if (ret == -1)
                C2pa.CheckError();
        }
    }

    /// <summary>
    /// Sets the signer on the context builder using a single signer.
    /// </summary>
    public void SetSigner(ISigner signer)
    {
        SetSigner(new SigningOptions { C2paSigner = signer });
    }


    /// <summary>
    /// Sets signer configuration on the context builder, including optional
    /// identity-signing parameters.
    /// </summary>
    public ContextBuilder SetSigner(SigningOptions options)
    {
        using var signer = new Signer(options);
        return SetSigner(signer);
    }

    internal ContextBuilder SetSigner(Signer signer)
    {
        EnsureNotBuilt();
        int ret;
        unsafe
        {
            ret = C2paBindings.context_builder_set_signer(builder, signer);
        }

        // The native builder takes ownership of the signer even when it rejects it.
        var signerHandles = signer.DetachHandles();
        if (ret == -1)
        {
            signerHandles.Dispose();
            C2pa.CheckError();
        }
        handles.Transfer(signerHandles);
        return this;
    }

    // Every context gets a progress callback that forwards checkpoints to the operation running on the calling
    // thread, so each operation sees only its own progress reporter and cancellation token.
    private unsafe void SetProgressDispatcher(ContextState state)
    {
        var dispatcherHandle = handles.AddObject(state);
        var ret = C2paBindings.context_builder_set_progress_callback(builder, (void*)GCHandle.ToIntPtr(dispatcherHandle), &OnProgress);
        if (ret != 0)
        {
            handles.RemoveAndFree(dispatcherHandle);
            C2pa.CheckError();
            throw new InvalidOperationException("Failed to set the progress callback.");
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int OnProgress(void* context, C2paProgressPhase phase, uint current, uint total)
    {
        try
        {
            var state = (ContextState)GCHandle.FromIntPtr((nint)context).Target!;
            return Operation.OnProgress(state, phase, current, total);
        }
        catch (Exception ex)
        {
            // Zero stops the operation; the exception becomes the C2paException's inner exception.
            C2pa.ReportCallbackException(ex);
            return 0;
        }
    }

    /// <summary>
    /// Sets the HTTP resolver on the context builder.
    /// </summary>
    public ContextBuilder SetHttpResolver(IHttpResolver resolver)
    {
        EnsureNotBuilt();
        var c2paResolver = new C2paHttpResolver(resolver);
        int ret;
        unsafe
        {
            ret = C2paBindings.context_builder_set_http_resolver(builder, c2paResolver);
        }

        // The native builder takes ownership of the resolver even when it rejects it.
        var resolverHandle = c2paResolver.DetachHandle();
        if (ret == -1)
        {
            resolverHandle.Free();
            C2pa.CheckError();
        }
        handles.Add(resolverHandle);
        return this;
    }

    /// <summary>
    /// Consumes this builder and produces an immutable <see cref="Context"/>.
    /// </summary>
    public Context Build()
    {
        var contextHandles = new GCHandleCollection();
        unsafe
        {
            var ctx = BuildNative(contextHandles, out var state);
            return new Context(ctx, contextHandles, state);
        }
    }

    // Builds the native context and moves the callback handles it uses into contextHandles.
    internal unsafe C2paContext* BuildNative(GCHandleCollection contextHandles, out ContextState state)
    {
        EnsureNotBuilt();
        state = new ContextState();
        SetProgressDispatcher(state);

        var ctx = C2paBindings.context_builder_build(builder);
        // The native call consumes the builder regardless of success.
        builder = null;
        if (ctx == null)
        {
            C2pa.CheckError();
            throw new InvalidOperationException("Failed to build context.");
        }

        contextHandles.Transfer(handles);
        return ctx;
    }

    public void Dispose()
    {
        unsafe
        {
            if (builder != null)
            {
                C2paBindings.free(builder);
                builder = null;
            }
        }
        handles.Dispose();
        handles = new GCHandleCollection();
    }

    private unsafe void EnsureNotBuilt()
    {
        if (builder == null)
            throw new ObjectDisposedException(nameof(ContextBuilder));
    }
}