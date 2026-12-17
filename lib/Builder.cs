// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using System.Diagnostics.CodeAnalysis;

namespace ContentAuthenticity;

public partial class Builder : IDisposable
{
    // Native builder_with_* calls consume this handle, even when they return null.
    private unsafe C2paBuilder* handle;

    private Context? context;

    internal unsafe bool IsDisposed => handle == null;

    private unsafe C2paBuilder* Handle
    {
        get
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            return handle;
        }
    }

    /// <summary>
    /// Creates a new <see cref="Builder"/> bound to the given <see cref="Context"/>.
    /// </summary>
    public Builder(Context context)
    {
        ArgumentNullException.ThrowIfNull((object)context, nameof(context));
        context.AcquireLease();
        try
        {
            unsafe
            {
                var builder = C2paBindings.builder_from_context(context);
                if (builder == null)
                {
                    C2pa.CheckError();
                    throw new InvalidOperationException("Failed to create builder.");
                }
                handle = builder;
            }
        }
        catch
        {
            context.ReleaseLease();
            throw;
        }
        this.context = context;
    }

    public static unsafe implicit operator C2paBuilder*(Builder builder)
    {
        return builder.Handle;
    }

    private ContextState State
    {
        get
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            return context!.State;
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

    public static string[] SupportedMimeTypes
    {
        get
        {
            unsafe
            {
                nuint count = 0;
                var buffer = C2paBindings.builder_supported_mime_types(&count);
                return Utils.FromCStringArray(buffer, (uint)count);
            }
        }
    }


    public Builder WithDefinition(ManifestDefinition manifest)
    {
        return WithDefinition(manifest.ToJson());
    }

    public Builder WithDefinition(string manifest)
    {
        var bytes = Encoding.UTF8.GetBytes(manifest);
        unsafe
        {
            fixed (byte* p = bytes)
            {
                handle = C2paBindings.builder_with_definition(Handle, (sbyte*)p);
                if (handle == null)
                    C2pa.CheckError();
                return this;
            }
        }
    }

    /// <summary>Loads the builder from an archive written by <see cref="ToArchive(string, IProgress{OperationProgress}?, CancellationToken)"/>.</summary>
    /// <param name="archivePath">The archive file.</param>
    /// <param name="progress">Receives progress reports on the calling thread while the archive is read.</param>
    /// <param name="cancellationToken">Cancels loading the archive.</param>
    /// <exception cref="OperationCanceledException">
    /// Loading was canceled. The builder is disposed unless cancellation was requested before the archive was read.
    /// </exception>
    public Builder WithArchive(string archivePath, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        Operation.ThrowIfCanceled(State, cancellationToken);
        using var stream = File.OpenRead(archivePath);
        return WithArchive(stream, progress, cancellationToken);
    }

    /// <summary>Loads the builder from an archive written by <see cref="ToArchive(Stream, IProgress{OperationProgress}?, CancellationToken)"/>.</summary>
    /// <param name="stream">The archive.</param>
    /// <param name="progress">Receives progress reports on the calling thread while the archive is read.</param>
    /// <param name="cancellationToken">Cancels loading the archive.</param>
    /// <exception cref="OperationCanceledException">
    /// Loading was canceled. The builder is disposed unless cancellation was requested before the archive was read.
    /// </exception>
    public Builder WithArchive(Stream stream, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        using var operation = Operation.Begin(State, progress, cancellationToken);
        try
        {
            using var c2paStream = new StreamAdapter(stream);
            unsafe
            {
                handle = C2paBindings.builder_with_archive(Handle, c2paStream);
                if (handle == null)
                    C2pa.CheckError();
                ReleaseOnCallbackFailure();
                return this;
            }
        }
        catch (C2paException ex) when (operation.TryGetCanceledException(ex, out var canceled))
        {
            throw canceled;
        }
    }

    /// <summary>
    /// Writes the builder's state to an archive file that <see cref="WithArchive(string, IProgress{OperationProgress}?, CancellationToken)"/> can load.
    /// </summary>
    /// <remarks>
    /// The archive is written to a temporary file in the destination directory and renamed to
    /// <paramref name="path"/> only after it is complete, so a failure or cancellation leaves an existing file unchanged.
    /// </remarks>
    /// <param name="path">The archive file path.</param>
    /// <param name="overwrite"><see langword="true"/> to replace an existing file.</param>
    /// <param name="progress">Receives progress reports on the calling thread while the archive is written.</param>
    /// <param name="cancellationToken">Cancels writing the archive. The builder stays usable.</param>
    /// <exception cref="IOException"><paramref name="path"/> exists and <paramref name="overwrite"/> is <see langword="false"/>.</exception>
    public void ToArchive(string path, bool overwrite = false, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        Operation.ThrowIfCanceled(State, cancellationToken);
        WriteFile(ResolvePath(path), overwrite, stream =>
        {
            ToArchive(stream, progress, cancellationToken);
            return true;
        });
    }

    /// <summary>Writes the builder's state to an archive that <see cref="WithArchive(Stream, IProgress{OperationProgress}?, CancellationToken)"/> can load.</summary>
    /// <param name="stream">The destination of the archive.</param>
    /// <param name="progress">Receives progress reports on the calling thread while the archive is written.</param>
    /// <param name="cancellationToken">Cancels writing the archive. The builder stays usable.</param>
    public void ToArchive(Stream stream, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        using var operation = Operation.Begin(State, progress, cancellationToken);
        try
        {
            using var c2paStream = new StreamAdapter(stream);
            unsafe
            {
                var ret = C2paBindings.builder_to_archive(Handle, c2paStream);
                if (ret == -1)
                    C2pa.CheckError();
                C2pa.ThrowIfCallbackFailed();
            }
        }
        catch (C2paException ex) when (operation.TryGetCanceledException(ex, out var canceled))
        {
            throw canceled;
        }
    }

    /// <summary>
    /// Signs the source stream and writes the output and manifest to the destination stream.
    /// </summary>
    /// <remarks>
    /// Both streams are owned by the caller and are not disposed. The signed output is written directly to
    /// <paramref name="dest"/>, so if signing fails it may contain partial output.
    /// </remarks>
    /// <param name="source">The source stream to read from.</param>
    /// <param name="dest">The destination stream to write signed content to.</param>
    /// <param name="format">The media format (e.g., "image/jpeg", "video/mp4").</param>
    /// <param name="signer">Optional signer. If null, uses the signer from the context.</param>
    /// <param name="progress">Receives progress reports on the calling thread while the asset is signed.</param>
    /// <param name="cancellationToken">Cancels signing.</param>
    /// <returns>The C2PA manifest bytes.</returns>
    /// <exception cref="OperationCanceledException">
    /// Signing was canceled. The builder remains usable, but the contents of <paramref name="dest"/> are undefined.
    /// </exception>
    public byte[] Sign(Stream source, Stream dest, string format, ISigner? signer = null, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        using var operation = Operation.Begin(State, progress, cancellationToken);
        try
        {
            using var inputStream = new StreamAdapter(source);
            using var outputStream = new StreamAdapter(dest);
            unsafe
            {
                fixed (byte* formatBytes = Encoding.UTF8.GetBytes(format))
                {
                    byte* manifest = null;
                    using var wrappedSigner = signer == null ? null : new Signer(signer);

                    // Keep var inference here so the native return type maps correctly on each platform.
                    var ret = wrappedSigner != null
                        ? C2paBindings.builder_sign(Handle, (sbyte*)formatBytes, inputStream, outputStream, wrappedSigner, &manifest)
                        : C2paBindings.builder_sign_context(Handle, (sbyte*)formatBytes, inputStream, outputStream, &manifest);

                    if (ret == -1)
                        C2pa.CheckError();

                    var bytes = new byte[ret];
                    Marshal.Copy((nint)manifest, bytes, 0, bytes.Length);
                    C2paBindings.free(manifest);
                    C2pa.ThrowIfCallbackFailed();
                    return bytes;
                }
            }
        }
        catch (C2paException ex) when (operation.TryGetCanceledException(ex, out var canceled))
        {
            throw canceled;
        }
    }

    /// <summary>
    /// Signs the input file and writes the signed output to the destination file.
    /// </summary>
    /// <remarks>
    /// The input is opened read-only and is never modified. The signed output is written to a temporary file
    /// in the destination directory and renamed to <paramref name="output"/> only after signing succeeds, so a
    /// failed operation leaves an existing destination unchanged, does not create an absent one, and removes
    /// the temporary file.
    /// </remarks>
    /// <param name="input">The input file path to read from.</param>
    /// <param name="output">The output file path to write signed content to. It must differ from <paramref name="input"/>.</param>
    /// <param name="format">Optional media format. If null, inferred from the input file extension.</param>
    /// <param name="signer">Optional signer. If null, uses the signer from the context.</param>
    /// <param name="overwrite"><see langword="true"/> to replace an existing <paramref name="output"/> file.</param>
    /// <param name="progress">Receives progress reports on the calling thread while the asset is signed.</param>
    /// <param name="cancellationToken">Cancels signing. <paramref name="output"/> is left unchanged.</param>
    /// <returns>The C2PA manifest bytes.</returns>
    /// <exception cref="ArgumentException"><paramref name="input"/> and <paramref name="output"/> are the same path.</exception>
    /// <exception cref="IOException"><paramref name="output"/> exists and <paramref name="overwrite"/> is <see langword="false"/>,
    /// or it is the input file through another alias, or it is in use.</exception>
    /// <exception cref="OperationCanceledException">Signing was canceled. The builder remains usable.</exception>
    public byte[] Sign(string input, string output, string? format = null, ISigner? signer = null, bool overwrite = false, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(input);
        ArgumentException.ThrowIfNullOrEmpty(output);
        Operation.ThrowIfCanceled(State, cancellationToken);
        var inputPath = ResolvePath(input);
        var outputPath = ResolvePath(output);
        if (string.Equals(inputPath, outputPath, PathComparison))
            throw new ArgumentException($"The output path must not refer to the input file '{inputPath}'.", nameof(output));

        format ??= input.GetMimeType();
        using var inputStream = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (overwrite)
            ThrowIfInUse(outputPath);
        return WriteFile(outputPath, overwrite, outputStream => Sign(inputStream, outputStream, format, signer, progress, cancellationToken));
    }

    /// <summary>
    /// Add a resource to the C2PA builder.
    /// </summary>
    public void AddResource(string identifier, string path)
    {
        using var stream = File.OpenRead(path);
        AddResource(identifier, stream);
    }

    public void AddResource(string identifier, Stream stream)
    {
        using StreamAdapter resourceStream = new(stream);
        unsafe
        {
            fixed (byte* identifierBytes = Encoding.UTF8.GetBytes(identifier))
            {
                var ret = C2paBindings.builder_add_resource(Handle, (sbyte*)identifierBytes, resourceStream);
                if (ret == -1)
                    C2pa.CheckError();
                ReleaseOnCallbackFailure();
            }
        }
    }

    /// <summary>
    /// Sets the C2PA builder to not embed the manifest in the output file.
    /// </summary>
    public void SetNoEmbed()
    {
        unsafe
        {
            C2paBindings.builder_set_no_embed(Handle);
        }
    }

    public void SetIntent(C2paBuilderIntent intent, C2paDigitalSourceType sourceType)
    {
        unsafe
        {
            var ret = C2paBindings.builder_set_intent(Handle, intent, sourceType);
            if (ret == -1)
                C2pa.CheckError();
        }
    }

    public void SetBasePath(string path)
    {
        unsafe
        {
            fixed (byte* pathBytes = Encoding.UTF8.GetBytes(path))
            {
                var ret = C2paBindings.builder_set_base_path(Handle, (sbyte*)pathBytes);
                if (ret == -1)
                    C2pa.CheckError();
            }
        }
    }

    public void SetRemoteUrl(Uri uri)
    {
        unsafe
        {
            fixed (byte* urlBytes = Encoding.UTF8.GetBytes(uri.ToString()))
            {
                var ret = C2paBindings.builder_set_remote_url(Handle, (sbyte*)urlBytes);
                if (ret == -1)
                    C2pa.CheckError();
            }
        }
    }

    /// <summary>
    /// Gets or sets the builder's manifest label. Returns <see langword="null"/> if none is set.
    /// </summary>
    /// <exception cref="ArgumentNullException">The assigned label is <see langword="null"/>.</exception>
    [DisallowNull]
    public string? Label
    {
        get
        {
            unsafe
            {
                sbyte* label = null;
                var ret = C2paBindings.builder_label(Handle, &label);
                if (ret == -1)
                    C2pa.CheckError();
                if (ret == 0)
                    return null;
                if (ret != 1 || label == null)
                    throw new InvalidOperationException("The native builder returned an invalid manifest label.");
                return Utils.FromCString(label);
            }
        }

        set
        {
            ArgumentNullException.ThrowIfNull(value);
            unsafe
            {
                fixed (byte* labelBytes = Encoding.UTF8.GetBytes(value))
                {
                    var ret = C2paBindings.builder_set_label(Handle, (sbyte*)labelBytes);
                    if (ret == -1)
                        C2pa.CheckError();
                }
            }
        }
    }

    /**
    * Adds an action assertion to the manifest.
    */
    public void AddAction(Schema.ActionItemV2 action)
    {
        AddAction(action.ToJson());
    }

    /// <summary>
    /// Adds an action assertion to the manifest.
    /// </summary>
    public void AddAction(string actionJson)
    {
        var actionBytes = Encoding.UTF8.GetBytes(actionJson);
        unsafe
        {
            fixed (byte* json = actionBytes)
            {
                var ret = C2paBindings.builder_add_action(Handle, (sbyte*)json);
                if (ret == -1)
                    C2pa.CheckError();
            }
        }
    }

    /// <summary>
    /// Adds an ingredient read from <paramref name="file"/>.
    /// </summary>
    /// <param name="ingredient">The ingredient definition.</param>
    /// <param name="file">The ingredient asset. Its format is inferred from the file extension.</param>
    /// <param name="progress">Receives progress reports on the calling thread while the ingredient is read.</param>
    /// <param name="cancellationToken">Cancels adding the ingredient.</param>
    /// <exception cref="OperationCanceledException">
    /// Adding the ingredient was canceled. The builder is disposed unless cancellation was requested before the
    /// ingredient was read.
    /// </exception>
    public void AddIngredient(Ingredient ingredient, string file, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        Operation.ThrowIfCanceled(State, cancellationToken);
        using var stream = File.OpenRead(file);
        AddIngredient(ingredient.ToJson(), Utils.GetMimeTypeFromExtension(Path.GetExtension(file)), stream, progress, cancellationToken);
    }

    /// <summary>
    /// Adds an ingredient read from <paramref name="stream"/>.
    /// </summary>
    /// <param name="ingredientJson">The ingredient definition JSON.</param>
    /// <param name="ingredientFormat">The MIME type or extension of the ingredient asset.</param>
    /// <param name="stream">The ingredient asset.</param>
    /// <param name="progress">Receives progress reports on the calling thread while the ingredient is read.</param>
    /// <param name="cancellationToken">Cancels adding the ingredient.</param>
    /// <exception cref="OperationCanceledException">
    /// Adding the ingredient was canceled. The builder is disposed unless cancellation was requested before the
    /// ingredient was read.
    /// </exception>
    public void AddIngredient(string ingredientJson, string ingredientFormat, Stream stream, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        using var operation = Operation.Begin(State, progress, cancellationToken);
        try
        {
            using var c2paStream = new StreamAdapter(stream);
            var jsonBytes = Encoding.UTF8.GetBytes(ingredientJson);
            var formatBytes = Encoding.UTF8.GetBytes(ingredientFormat);
            unsafe
            {
                fixed (byte* format = formatBytes)
                fixed (byte* json = jsonBytes)
                {
                    var ret = C2paBindings.builder_add_ingredient_from_stream(Handle, (sbyte*)json, (sbyte*)format, c2paStream);
                    if (ret == -1)
                        C2pa.CheckError();
                    ReleaseOnCallbackFailure();
                }
            }
        }
        catch (C2paException ex) when (operation.TryGetCanceledException(ex, out var canceled))
        {
            // The native SDK may have recorded part of the ingredient before it stopped.
            ReleaseHandle();
            throw canceled;
        }
    }

    /// <summary>
    /// Adds an ingredient to this builder from a C2PA ingredient archive
    /// stream previously written by <see cref="WriteIngredientToArchive"/>.
    /// </summary>
    /// <param name="stream">The ingredient archive.</param>
    /// <param name="progress">Receives progress reports on the calling thread while the archive is read.</param>
    /// <param name="cancellationToken">Cancels adding the ingredient.</param>
    /// <exception cref="OperationCanceledException">
    /// Adding the ingredient was canceled. The builder is disposed unless cancellation was requested before the
    /// archive was read.
    /// </exception>
    public void AddIngredientFromArchive(Stream stream, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        using var operation = Operation.Begin(State, progress, cancellationToken);
        try
        {
            using var c2paStream = new StreamAdapter(stream);
            unsafe
            {
                var ret = C2paBindings.builder_add_ingredient_from_archive(Handle, c2paStream);
                if (ret == -1)
                    C2pa.CheckError();
                ReleaseOnCallbackFailure();
            }
        }
        catch (C2paException ex) when (operation.TryGetCanceledException(ex, out var canceled))
        {
            // The native SDK may have recorded part of the ingredient before it stopped.
            ReleaseHandle();
            throw canceled;
        }
    }

    /// <summary>
    /// Writes a single-ingredient C2PA archive to the destination stream.
    /// The archive can later be loaded with <see cref="AddIngredientFromArchive"/>.
    /// Requires the <c>generate_c2pa_archive</c> builder setting to be enabled.
    /// </summary>
    /// <param name="ingredientId">The ingredient's label or instance ID.</param>
    /// <param name="stream">The destination of the archive.</param>
    /// <param name="progress">Receives progress reports on the calling thread while the archive is written.</param>
    /// <param name="cancellationToken">Cancels writing the archive. The builder stays usable.</param>
    public void WriteIngredientToArchive(string ingredientId, Stream stream, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        using var operation = Operation.Begin(State, progress, cancellationToken);
        try
        {
            using var c2paStream = new StreamAdapter(stream);
            unsafe
            {
                fixed (byte* idBytes = Encoding.UTF8.GetBytes(ingredientId))
                {
                    var ret = C2paBindings.builder_write_ingredient_archive(Handle, (sbyte*)idBytes, c2paStream);
                    if (ret == -1)
                        C2pa.CheckError();
                    C2pa.ThrowIfCallbackFailed();
                }
            }
        }
        catch (C2paException ex) when (operation.TryGetCanceledException(ex, out var canceled))
        {
            throw canceled;
        }
    }

    /// <summary>
    /// Returns whether a placeholder manifest is required for the given format.
    /// </summary>
    public bool NeedsPlaceholder(string format)
    {
        unsafe
        {
            fixed (byte* formatBytes = Encoding.UTF8.GetBytes(format))
            {
                var ret = C2paBindings.builder_needs_placeholder(Handle, (sbyte*)formatBytes);
                if (ret == -1)
                    C2pa.CheckError();
                return ret == 1;
            }
        }
    }

    /// <summary>
    /// Returns the hash binding type that this builder will use for the given format.
    /// </summary>
    public C2paHashType GetHashType(string format)
    {
        unsafe
        {
            C2paHashType hashType;
            fixed (byte* formatBytes = Encoding.UTF8.GetBytes(format))
            {
                var ret = C2paBindings.builder_hash_type(Handle, (sbyte*)formatBytes, &hashType);
                if (ret == -1)
                    C2pa.CheckError();
            }
            return hashType;
        }
    }

    /// <summary>
    /// Creates a composed placeholder manifest for the given format. The
    /// placeholder bytes can be embedded directly into an asset to reserve
    /// space for the final signed manifest.
    /// </summary>
    /// <remarks>
    /// Configure a signer on the Context before creating this builder. Its reserve
    /// size determines the placeholder size. Keep the same builder for hashing and
    /// signing. The returned bytes are already formatted for embedding.
    /// </remarks>
    public byte[] Placeholder(string format)
    {
        unsafe
        {
            fixed (byte* formatBytes = Encoding.UTF8.GetBytes(format))
            {
                byte* manifest = null;
                var ret = C2paBindings.builder_placeholder(Handle, (sbyte*)formatBytes, &manifest);
                if (ret == -1)
                    C2pa.CheckError();
                var bytes = new byte[ret];
                if (ret > 0 && manifest != null)
                {
                    Marshal.Copy((nint)manifest, bytes, 0, bytes.Length);
                    C2paBindings.free(manifest);
                }
                return bytes;
            }
        }
    }

    /// <summary>
    /// Converts raw application/c2pa manifest bytes into the representation
    /// required for embedding in the specified asset format.
    /// </summary>
    public byte[] ComposeManifest(string format, ReadOnlySpan<byte> manifest)
    {
        unsafe
        {
            fixed (byte* formatBytes = Encoding.UTF8.GetBytes(format + '\0'))
            fixed (byte* manifestBytes = manifest)
            {
                byte* result = null;
                try
                {
                    var length = C2paBindings.builder_compose_manifest(Handle, (sbyte*)formatBytes,
                        manifestBytes, (nuint)manifest.Length, &result);
                    if (length == -1)
                        C2pa.CheckError();
                    var bytes = new byte[checked((int)length)];
                    if (bytes.Length > 0)
                        Marshal.Copy((nint)result, bytes, 0, bytes.Length);
                    return bytes;
                }
                finally
                {
                    if (result != null)
                        C2paBindings.free(result);
                }
            }
        }
    }

    /// <summary>
    /// Signs the manifest and returns composed bytes ready for embedding.
    /// Operates in placeholder mode (after <see cref="Placeholder"/>) or
    /// direct mode (when a hard binding assertion already exists).
    /// </summary>
    /// <remarks>
    /// Uses the signer configured on the Context. After <see cref="Placeholder"/>,
    /// the result has the same length for in-place replacement. Update the hard-binding
    /// hash before signing. The result is already formatted for embedding.
    /// </remarks>
    /// <param name="format">The MIME type or extension of the asset.</param>
    /// <param name="progress">Receives progress reports on the calling thread while the manifest is signed.</param>
    /// <param name="cancellationToken">Cancels signing.</param>
    /// <exception cref="OperationCanceledException">Signing was canceled. The builder remains usable.</exception>
    public byte[] SignEmbeddable(string format, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        using var operation = Operation.Begin(State, progress, cancellationToken);
        C2pa.ClearCallbackException();
        try
        {
            unsafe
            {
                fixed (byte* formatBytes = Encoding.UTF8.GetBytes(format))
                {
                    byte* manifest = null;
                    var ret = C2paBindings.builder_sign_embeddable(Handle, (sbyte*)formatBytes, &manifest);
                    if (ret == -1)
                        C2pa.CheckError();
                    var bytes = new byte[ret];
                    if (ret > 0 && manifest != null)
                    {
                        Marshal.Copy((nint)manifest, bytes, 0, bytes.Length);
                        C2paBindings.free(manifest);
                    }
                    C2pa.ThrowIfCallbackFailed();
                    return bytes;
                }
            }
        }
        catch (C2paException ex) when (operation.TryGetCanceledException(ex, out var canceled))
        {
            throw canceled;
        }
        finally
        {
            C2pa.ClearCallbackException();
        }
    }

    /// <summary>
    /// Sets the byte exclusion ranges on the DataHash assertion. Each pair is
    /// <c>(start, length)</c> in bytes.
    /// </summary>
    /// <remarks>
    /// After embedding the placeholder, register its actual location before calling
    /// <see cref="UpdateHashFromStream"/>. BMFF uses automatic manifest-box exclusions
    /// and does not require this DataHash-specific step.
    /// </remarks>
    public void SetDataHashExclusions(IReadOnlyList<(ulong Start, ulong Length)> exclusions)
    {
        var flat = new ulong[exclusions.Count * 2];
        for (int i = 0; i < exclusions.Count; i++)
        {
            flat[i * 2] = exclusions[i].Start;
            flat[i * 2 + 1] = exclusions[i].Length;
        }
        unsafe
        {
            fixed (ulong* p = flat)
            {
                var ret = C2paBindings.builder_set_data_hash_exclusions(Handle, p, (nuint)exclusions.Count);
                if (ret != 0)
                    C2pa.CheckError();
            }
        }
    }

    /// <summary>
    /// Configures the hasher to produce a Merkle tree per mdat using fixed
    /// size leaf chunks (in KB).
    /// </summary>
    public void SetFixedSizeMerkle(nuint fixedSizeKb)
    {
        unsafe
        {
            var ret = C2paBindings.builder_set_fixed_size_merkle(Handle, fixedSizeKb);
            if (ret == -1)
                C2pa.CheckError();
        }
    }

    /// <summary>
    /// Generates mdat leaf hashes for the asset. Data should be supplied in
    /// the order it is written to the mdat.
    /// </summary>
    public void HashMdatBytes(nuint mdatId, ReadOnlySpan<byte> data, bool largeSize)
    {
        unsafe
        {
            fixed (byte* dataPtr = data)
            {
                var ret = C2paBindings.builder_hash_mdat_bytes(Handle, mdatId, dataPtr, (nuint)data.Length, largeSize ? (byte)1 : (byte)0);
                if (ret == -1)
                    C2pa.CheckError();
            }
        }
    }

    /// <summary>
    /// Updates the hard binding assertion (DataHash, BmffHash or BoxHash) by
    /// hashing the supplied asset stream.
    /// </summary>
    /// <param name="stream">The asset stream.</param>
    /// <param name="format">The MIME type or extension of the asset.</param>
    /// <param name="progress">Receives progress reports on the calling thread while the asset is hashed.</param>
    /// <param name="cancellationToken">Cancels hashing.</param>
    /// <exception cref="OperationCanceledException">
    /// Hashing was canceled. The builder is disposed unless cancellation was requested before hashing started.
    /// </exception>
    public void UpdateHashFromStream(Stream stream, string format, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        using var operation = Operation.Begin(State, progress, cancellationToken);
        try
        {
            using var c2paStream = new StreamAdapter(stream);
            unsafe
            {
                fixed (byte* formatBytes = Encoding.UTF8.GetBytes(format))
                {
                    var ret = C2paBindings.builder_update_hash_from_stream(Handle, (sbyte*)formatBytes, c2paStream);
                    if (ret == -1)
                        C2pa.CheckError();
                    ReleaseOnCallbackFailure();
                }
            }
        }
        catch (C2paException ex) when (operation.TryGetCanceledException(ex, out var canceled))
        {
            // The native SDK may have updated part of the hard binding before it stopped.
            ReleaseHandle();
            throw canceled;
        }
    }

    // A callback failure the native SDK recovered from can leave misleading state in the builder,
    // such as an ingredient recorded with a data-hash mismatch, so the builder is released.
    private void ReleaseOnCallbackFailure()
    {
        try
        {
            C2pa.ThrowIfCallbackFailed();
        }
        catch
        {
            ReleaseHandle();
            throw;
        }
    }

    private unsafe void ReleaseHandle()
    {
        if (handle != null)
        {
            C2paBindings.free(handle);
            handle = null;
        }
    }

    public static string GenerateInstanceID() => $"xmp:iid:{Guid.NewGuid()}";

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    // Resolves the full path and a final symbolic link, so aliases of the same file compare equal and
    // writing through a link replaces its target rather than the link.
    private static string ResolvePath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var file = new FileInfo(fullPath);
        return file.LinkTarget == null ? fullPath : file.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? fullPath;
    }

    // The input is open with FileShare.Read, so an exclusive open of the output fails when it is the same file,
    // including through aliases that path comparison misses, such as symlinked directories or case-insensitive mounts.
    // On Unix, FileShare is emulated with advisory locks, so this is best effort (no NFS or disabled locking). An
    // undetected alias can't corrupt the input, because WriteFile renames the complete output into place.
    private static void ThrowIfInUse(string path)
    {
        if (!File.Exists(path))
            return;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        }
        catch (IOException ex) when (ex is not FileNotFoundException and not DirectoryNotFoundException)
        {
            throw new IOException($"The output file '{path}' is the input file or is in use by another process.", ex);
        }
    }

    private static T WriteFile<T>(string path, bool overwrite, Func<Stream, T> write)
    {
        if (!overwrite && File.Exists(path))
            throw new IOException($"The file '{path}' already exists.");

        var directory = Path.GetDirectoryName(path) ?? throw new ArgumentException($"'{path}' is not a file path.", nameof(path));
        var tempPath = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            T result;
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                result = write(stream);
                stream.Flush(flushToDisk: true);
            }

            // Without overwrite, the move also fails if the destination was created while writing. On Unix this
            // is best effort: File.Move checks for the destination and then renames, so a file created between
            // the two can still be replaced.
            File.Move(tempPath, path, overwrite);
            return result;
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}