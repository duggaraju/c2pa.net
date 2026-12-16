// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

namespace ContentAuthenticity;

public sealed partial class Reader : IDisposable
{
    // Native reader_with_* calls consume this handle, even when they return null.
    private unsafe C2paReader* handle;

    private Context? context;

    internal unsafe bool IsDisposed => handle == null;

    private unsafe C2paReader* Handle
    {
        get
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            return handle;
        }
    }

    /// <summary>
    /// Creates a new <see cref="Reader"/> bound to the given <see cref="Context"/>.
    /// </summary>
    public Reader(Context context)
    {
        ArgumentNullException.ThrowIfNull((object)context, nameof(context));
        Initialize(context);
    }

    /// <summary>
    /// Creates a new <see cref="Reader"/> with its own default context.
    /// Use <see cref="Reader(Context)"/> to share settings, a resolver or cancellation between readers.
    /// </summary>
    public Reader()
    {
        // The reader keeps its own lease on the context and the native reader keeps the native context alive.
        using var context = new Context();
        Initialize(context);
    }

    private void Initialize(Context context)
    {
        context.AcquireLease();
        try
        {
            unsafe
            {
                var reader = C2paBindings.reader_from_context(context);
                if (reader == null)
                {
                    C2pa.CheckError();
                    throw new InvalidOperationException("Failed to create reader.");
                }
                handle = reader;
            }
        }
        catch
        {
            context.ReleaseLease();
            throw;
        }
        this.context = context;
    }

    private ContextState State
    {
        get
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            return context!.State;
        }
    }

    public static string[] SupportedMimeTypes
    {
        get
        {
            unsafe
            {
                nuint count = 0;
                var buffer = C2paBindings.reader_supported_mime_types(&count);
                return Utils.FromCStringArray(buffer, (uint)count);
            }
        }
    }

    public void Dispose()
    {
        unsafe
        {
            if (!IsDisposed)
            {
                C2paBindings.free(handle);
                handle = null;
            }
        }
        Interlocked.Exchange(ref context, null)?.ReleaseLease();
    }

    /// <summary>
    /// Configures this reader with a fragmented BMFF asset by supplying both
    /// the main asset stream and a fragment stream. Used for fragmented MP4
    /// where manifests are stored in separate fragments.
    /// </summary>
    /// <param name="stream">The main asset stream.</param>
    /// <param name="fragment">The fragment stream.</param>
    /// <param name="format">The MIME type or extension of the asset.</param>
    /// <param name="progress">Receives progress reports on the calling thread while the asset is read.</param>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <exception cref="OperationCanceledException">
    /// Reading was canceled. The reader is disposed unless cancellation was requested before reading started.
    /// </exception>
    public Reader WithFragment(Stream stream, Stream fragment, string format, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        using var operation = Operation.Begin(State, progress, cancellationToken);
        try
        {
            unsafe
            {
                using var c2paStream = new StreamAdapter(stream);
                using var fragmentStream = new StreamAdapter(fragment);
                fixed (byte* formatBytes = Encoding.UTF8.GetBytes(format))
                {
                    Configure(C2paBindings.reader_with_fragment(Handle, (sbyte*)formatBytes, c2paStream, fragmentStream));
                }
            }
        }
        catch (C2paException ex) when (operation.TryGetCanceledException(ex, out var canceled))
        {
            throw canceled;
        }
        return this;
    }

    /// <summary>
    /// Configures this reader from a stream.
    /// </summary>
    /// <param name="stream">The asset stream.</param>
    /// <param name="format">The MIME type or extension of the asset.</param>
    /// <param name="progress">Receives progress reports on the calling thread while the asset is read.</param>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <exception cref="OperationCanceledException">
    /// Reading was canceled. The reader is disposed unless cancellation was requested before reading started.
    /// </exception>
    public Reader WithStream(Stream stream, string format, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        using var operation = Operation.Begin(State, progress, cancellationToken);
        try
        {
            unsafe
            {
                using var c2paStream = new StreamAdapter(stream);
                fixed (byte* formatBytes = Encoding.UTF8.GetBytes(format))
                {
                    Configure(C2paBindings.reader_with_stream(Handle, (sbyte*)formatBytes, c2paStream));
                }
            }
        }
        catch (C2paException ex) when (operation.TryGetCanceledException(ex, out var canceled))
        {
            throw canceled;
        }
        return this;
    }

    /// <summary>
    /// Configures this reader from a file path.
    /// If <paramref name="format"/> is null, the format is inferred from the
    /// file extension.
    /// </summary>
    /// <param name="path">The asset path.</param>
    /// <param name="format">The MIME type or extension of the asset, or <see langword="null"/> to use the file extension.</param>
    /// <param name="progress">Receives progress reports on the calling thread while the asset is read.</param>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <exception cref="OperationCanceledException">
    /// Reading was canceled. The reader is disposed unless cancellation was requested before reading started.
    /// </exception>
    public Reader WithFile(string path, string? format = null, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        Operation.ThrowIfCanceled(State, cancellationToken);
        using var stream = File.OpenRead(path);
        return WithStream(stream, format ?? path.GetMimeType(), progress, cancellationToken);
    }

    /// <summary>
    /// Configures this reader from a stream and detached manifest bytes.
    /// </summary>
    /// <param name="stream">The asset stream.</param>
    /// <param name="format">The MIME type or extension of the asset.</param>
    /// <param name="manifest">The detached manifest store.</param>
    /// <param name="progress">Receives progress reports on the calling thread while the asset is read.</param>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <exception cref="OperationCanceledException">
    /// Reading was canceled. The reader is disposed unless cancellation was requested before reading started.
    /// </exception>
    public Reader WithStreamAndManifest(Stream stream, string format, ReadOnlySpan<byte> manifest, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        using var operation = Operation.Begin(State, progress, cancellationToken);
        try
        {
            unsafe
            {
                using var c2paStream = new StreamAdapter(stream);
                fixed (byte* formatBytes = Encoding.UTF8.GetBytes(format))
                fixed (byte* manifestBytes = manifest)
                {
                    Configure(C2paBindings.reader_with_manifest_data_and_stream(Handle, (sbyte*)formatBytes, c2paStream, manifestBytes, (nuint)manifest.Length));
                }
            }
        }
        catch (C2paException ex) when (operation.TryGetCanceledException(ex, out var canceled))
        {
            throw canceled;
        }
        return this;
    }

    // Stores the reader returned by a consuming reader_with_* call. A callback that failed while the
    // native SDK recovered (for example, a stream read during hashing) makes the result untrustworthy,
    // so the reader is released instead of exposing a misleading validation state.
    private unsafe void Configure(C2paReader* result)
    {
        handle = result;
        if (handle == null)
            C2pa.CheckError();

        try
        {
            C2pa.ThrowIfCallbackFailed();
        }
        catch
        {
            if (handle != null)
            {
                C2paBindings.free(handle);
                handle = null;
            }
            throw;
        }
    }

    public string Json
    {
        get
        {
            unsafe
            {
                return Utils.FromCString(C2paBindings.reader_json(Handle));
            }
        }
    }

    public bool IsEmbedded
    {
        get
        {
            unsafe
            {
                return C2paBindings.reader_is_embedded(Handle) != 0;
            }
        }
    }

    public Uri? RemoteUrl
    {
        get
        {
            unsafe
            {
                var urlPtr = C2paBindings.reader_remote_url(Handle);
                return urlPtr == null ? null : new Uri(Utils.FromCString(urlPtr));
            }
        }
    }

    public string DetailedJson
    {
        get
        {
            unsafe
            {
                return Utils.FromCString(C2paBindings.reader_detailed_json(Handle));
            }
        }
    }

    public string CrJson
    {
        get
        {
            unsafe
            {
                return Utils.FromCString(C2paBindings.reader_crjson(Handle));
            }
        }
    }

    public void ResourceToStream(Uri uri, Stream stream)
    {
        unsafe
        {
            using var c2paStream = new StreamAdapter(stream);
            fixed (byte* uriBytes = Encoding.UTF8.GetBytes(uri.ToString()))
            {
                var result = C2paBindings.reader_resource_to_stream(Handle, (sbyte*)uriBytes, c2paStream);
                if (result < 0)
                    C2pa.CheckError();
                C2pa.ThrowIfCallbackFailed();
            }
        }
    }

    public ManifestStore Store => Json.FromJson<ManifestStore>();
}