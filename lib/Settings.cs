// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

namespace ContentAuthenticity;


/// <summary>
/// Managed wrapper around a native <see cref="Bindings.C2paSettings"/> handle.
/// </summary>

public sealed class C2paSettings : IDisposable
{
    private unsafe Bindings.C2paSettings* handle;

    internal unsafe Bindings.C2paSettings* Handle
    {
        get
        {
            ObjectDisposedException.ThrowIf(handle == null, this);
            return handle;
        }
    }

    /// <summary>
    /// Allocates a new, empty native settings object.
    /// </summary>
    public C2paSettings()
    {
        unsafe
        {
            var ptr = C2paBindings.settings_new();
            if (ptr == null)
                C2pa.CheckError();
            handle = ptr;
        }
    }

    public C2paSettings(string contents, string format = "json") : this()
    {
        Update(contents, format);
    }

    /// <summary>
    /// Updates this settings object from a serialized representation.
    /// </summary>
    public void Update(string contents, string format = "json")
    {
        unsafe
        {
            fixed (byte* s = Encoding.UTF8.GetBytes(contents))
            fixed (byte* f = Encoding.UTF8.GetBytes(format))
            {
                var ret = C2paBindings.settings_update_from_string(Handle, (sbyte*)s, (sbyte*)f);
                if (ret != 0)
                    C2pa.CheckError();
            }
        }
    }

    public void Update(Settings settings)
    {
        Update(settings.ToJson());
    }

    /// <summary>
    /// Sets a single setting value by JSON Pointer / dotted path.
    /// </summary>
    public void SetValue(string path, string value)
    {
        unsafe
        {
            fixed (byte* p = Encoding.UTF8.GetBytes(path))
            fixed (byte* v = Encoding.UTF8.GetBytes(value))
            {
                var ret = C2paBindings.settings_set_value(Handle, (sbyte*)p, (sbyte*)v);
                if (ret != 0)
                    C2pa.CheckError();
            }
        }
    }

    public void Dispose()
    {
        unsafe
        {
            if (handle == null)
                return;
            var r = C2paBindings.free(handle);
            handle = null;
            if (r != 0)
                C2pa.CheckError();
        }
    }
}