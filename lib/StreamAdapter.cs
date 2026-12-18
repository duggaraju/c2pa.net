// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

namespace ContentAuthenticity;

/// <summary>
/// Exposes a managed <see cref="Stream"/> to the native SDK for the duration of a single operation.
/// </summary>
/// <remarks>
/// The adapter owns the native stream and the handle that keeps the managed stream reachable from
/// native callbacks. Callback failures never cross the native boundary: they are reported through
/// the native error contract and surface as a <see cref="C2paException"/> whose
/// <see cref="Exception.InnerException"/> is the original exception.
/// </remarks>
internal sealed class StreamAdapter : IDisposable
{
    private unsafe C2paStream* stream;
    private GCHandle handle;

    public StreamAdapter(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        C2pa.ClearCallbackException();
        handle = GCHandle.Alloc(stream);
        unsafe
        {
            this.stream = C2paBindings.create_stream((StreamContext*)GCHandle.ToIntPtr(handle), &Read, &Seek, &Write, &Flush);
            if (this.stream == null)
            {
                handle.Free();
                C2pa.CheckError();
                throw new InvalidOperationException("Failed to create native stream.");
            }
        }
    }

    public static unsafe implicit operator C2paStream*(StreamAdapter adapter)
    {
        ObjectDisposedException.ThrowIf(adapter.stream == null, adapter);
        return adapter.stream;
    }

    public void Dispose()
    {
        unsafe
        {
            if (stream != null)
            {
                C2paBindings.release_stream(stream);
                stream = null;
            }
        }

        if (handle.IsAllocated)
            handle.Free();

        // A failure the native SDK recovered from must not be attached to a later, unrelated error.
        C2pa.ClearCallbackException();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe nint Read(StreamContext* context, byte* data, nint len)
    {
        try
        {
            Operation.ThrowIfCurrentCanceled();
            var count = (int)Math.Min(len, int.MaxValue);
            return GetStream(context).Read(new Span<byte>(data, count));
        }
        catch (Exception ex)
        {
            C2pa.ReportCallbackException(ex, "Io");
            return -1;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe nint Seek(StreamContext* context, nint offset, C2paSeekMode mode)
    {
        try
        {
            return checked((nint)GetStream(context).Seek(offset, ToSeekOrigin(mode)));
        }
        catch (Exception ex)
        {
            C2pa.ReportCallbackException(ex, "Io");
            return -1;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe nint Write(StreamContext* context, byte* data, nint len)
    {
        try
        {
            Operation.ThrowIfCurrentCanceled();
            var target = GetStream(context);
            for (nint written = 0; written < len;)
            {
                var count = (int)Math.Min(len - written, int.MaxValue);
                target.Write(new ReadOnlySpan<byte>(data + written, count));
                written += count;
            }
            return len;
        }
        catch (Exception ex)
        {
            C2pa.ReportCallbackException(ex, "Io");
            return -1;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe nint Flush(StreamContext* context)
    {
        try
        {
            GetStream(context).Flush();
            return 0;
        }
        catch (Exception ex)
        {
            C2pa.ReportCallbackException(ex, "Io");
            return -1;
        }
    }

    private static unsafe Stream GetStream(StreamContext* context)
    {
        return GCHandle.FromIntPtr((nint)context).Target as Stream
            ?? throw new ObjectDisposedException(nameof(StreamAdapter));
    }

    private static SeekOrigin ToSeekOrigin(C2paSeekMode mode)
    {
        return mode switch
        {
            C2paSeekMode.Start => SeekOrigin.Begin,
            C2paSeekMode.Current => SeekOrigin.Current,
            C2paSeekMode.End => SeekOrigin.End,
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Invalid C2paSeekMode value")
        };
    }
}