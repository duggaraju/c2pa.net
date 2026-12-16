// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

namespace ContentAuthenticity;


/// <summary>
/// Top  level SDK entry point.
/// </summary>
public static partial class C2pa
{
    /// <summary>
    /// The version of the Sdk.
    /// </summary>
    public static string Version { get; } = GetVersion();

    private unsafe static string GetVersion()
    {
        return Utils.FromCString(C2paBindings.version());
    }

    public static string[] SupportedMimeTypes => Reader.SupportedMimeTypes;

    // Native callbacks normally run synchronously on the thread that called into the SDK, so the
    // first managed exception from a callback is kept here and attached to the next C2paException.
    [ThreadStatic]
    private static Exception? callbackException;

    // The native SDK can recover from a failed callback (for example, a failed read while hashing
    // becomes a data-hash mismatch), so failures that invalidate the operation are tracked separately.
    [ThreadStatic]
    private static Exception? fatalCallbackException;

    [ThreadStatic]
    private static string? fatalCallbackType;

    internal static void CheckError()
    {
        string err;
        unsafe
        {
            err = Utils.FromCString(C2paBindings.error());
        }

        var cause = TakeCallbackException();
        if (string.IsNullOrEmpty(err))
        {
            if (cause != null)
                throw new C2paException("Callback", cause.Message, cause);
            return;
        }

        string errType = err.Split(' ')[0];
        string errMsg = err;

        throw new C2paException(errType, errMsg, cause);
    }

    /// <summary>
    /// Records a managed exception thrown by a native callback and sets the native
    /// last-error message so the failure can be reported back to the caller.
    /// </summary>
    /// <param name="fatal">
    /// <see langword="true"/> when the operation must fail even if the native SDK recovers from the
    /// callback failure; <see langword="false"/> for failures the SDK is designed to tolerate.
    /// </param>
    internal static void ReportCallbackException(Exception exception, string type = "Other", bool fatal = true)
    {
        callbackException ??= exception;
        if (fatal && fatalCallbackException == null)
        {
            fatalCallbackException = exception;
            fatalCallbackType = type;
        }
        SetError(type, exception.Message);
    }

    internal static Exception? TakeCallbackException()
    {
        var exception = fatalCallbackException ?? callbackException;
        ClearCallbackException();
        return exception;
    }

    /// <summary>
    /// Throws when a callback failed, or cancellation was requested, during a native operation that
    /// nevertheless reported success.
    /// </summary>
    internal static void ThrowIfCallbackFailed()
    {
        var exception = fatalCallbackException;
        if (exception == null)
        {
            Operation.ThrowIfCurrentCanceled();
            return;
        }

        var type = fatalCallbackType ?? "Other";
        ClearCallbackException();
        throw new C2paException(type, $"{type}: {exception.Message}", exception);
    }

    internal static void ClearCallbackException()
    {
        callbackException = null;
        fatalCallbackException = null;
        fatalCallbackType = null;
    }

    internal static void SetError(string type, string message)
    {
        unsafe
        {
            var ptr = Marshal.StringToCoTaskMemUTF8($"{type}: {message}");
            try
            {
                C2paBindings.error_set_last((sbyte*)ptr);
            }
            finally
            {
                Marshal.FreeCoTaskMem(ptr);
            }
        }
    }

}