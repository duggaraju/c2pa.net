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
        context.AcquireLease();
        try
        {
            unsafe
            {
                var reader = C2paBindings.reader_from_context(context.Handle);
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

    /// <summary>
    /// Creates a new bare <see cref="Reader"/> with default context and settings.
    /// Use <see cref="Reader(Context)"/> to construct a reader bound to an
    /// explicit <see cref="Context"/>.
    /// </summary>
    public Reader()
    {
        unsafe
        {
            var reader = C2paBindings.reader_new();
            if (reader == null)
                C2pa.CheckError();
            handle = reader;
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
    public Reader WithFragment(Stream stream, Stream fragment, string format)
    {
        unsafe
        {
            using var c2paStream = new StreamAdapter(stream);
            using var fragmentStream = new StreamAdapter(fragment);
            fixed (byte* formatBytes = Utils.ToUtf8CString(format))
            {
                Configure(C2paBindings.reader_with_fragment(Handle, (sbyte*)formatBytes, c2paStream, fragmentStream));
            }
        }
        return this;
    }

    /// <summary>
    /// Configures this reader from a stream.
    /// </summary>
    public Reader WithStream(Stream stream, string format)
    {
        unsafe
        {
            using var c2paStream = new StreamAdapter(stream);
            fixed (byte* formatBytes = Utils.ToUtf8CString(format))
            {
                Configure(C2paBindings.reader_with_stream(Handle, (sbyte*)formatBytes, c2paStream));
            }
        }
        return this;
    }

    /// <summary>
    /// Configures this reader from a file path.
    /// If <paramref name="format"/> is null, the format is inferred from the
    /// file extension.
    /// </summary>
    public Reader WithFile(string path, string? format = null)
    {
        using var stream = File.OpenRead(path);
        return WithStream(stream, format ?? path.GetMimeType());
    }

    /// <summary>
    /// Configures this reader from a stream and detached manifest bytes.
    /// </summary>
    public Reader WithStreamAndManifest(Stream stream, string format, ReadOnlySpan<byte> manifest)
    {
        unsafe
        {
            using var c2paStream = new StreamAdapter(stream);
            fixed (byte* formatBytes = Utils.ToUtf8CString(format))
            fixed (byte* manifestBytes = manifest)
            {
                Configure(C2paBindings.reader_with_manifest_data_and_stream(Handle, (sbyte*)formatBytes, c2paStream, manifestBytes, (nuint)manifest.Length));
            }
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
            fixed (byte* uriBytes = Utils.ToUtf8CString(uri.ToString()))
            {
                var result = C2paBindings.reader_resource_to_stream(Handle, (sbyte*)uriBytes, c2paStream);
                if (result < 0)
                    C2pa.CheckError();
                C2pa.ThrowIfCallbackFailed();
            }
        }
    }

    /// <summary>
    /// Reads <see cref="Json"/> from the native reader and deserializes it into a new
    /// <see cref="ManifestStore"/> on every access. Store the result in a variable to reuse it.
    /// </summary>
    /// <remarks>
    /// Each value is an independent snapshot. Changes to it don't affect the reader or other
    /// snapshots, and it stays valid after the reader is reconfigured or disposed.
    /// </remarks>
    public ManifestStore Store => Json.FromJson<ManifestStore>();
}