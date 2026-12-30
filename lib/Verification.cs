// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using ContentAuthenticity.Schema.Reader;

namespace ContentAuthenticity;

/// <summary>
/// Overall outcome of verifying the C2PA provenance of an asset.
/// </summary>
/// <remarks>
/// Verification establishes who signed the provenance and whether the asset changed after signing.
/// It does not establish that the content or the claims in the manifest are factually accurate.
/// </remarks>
public enum VerificationStatus
{
    /// <summary>The asset has no C2PA manifest.</summary>
    Unsigned,

    /// <summary>A manifest was found but its integrity was not checked, for example because
    /// <c>verify.verify_after_reading</c> is disabled.</summary>
    NotVerified,

    /// <summary>The manifest failed validation. See <see cref="VerificationResult.Failures"/>.</summary>
    Invalid,

    /// <summary>The manifest is intact, but the SDK did not report it as fully trusted, for example because
    /// the signer is untrusted, trust was not checked, or a tolerated failure such as a CAWG identity or
    /// ingredient failure was reported. See <see cref="VerificationResult.Trust"/> for the signer.</summary>
    Valid,

    /// <summary>The manifest is intact and the signing credential chains to a configured trust anchor.</summary>
    Trusted,
}

/// <summary>
/// Whether the active manifest and the asset are unchanged since signing.
/// </summary>
public enum IntegrityStatus
{
    /// <summary>The claim produced no validation results, for example because <c>verify.verify_after_reading</c>
    /// is disabled, so integrity is unknown. CAWG identity results alone do not count.</summary>
    NotChecked,

    /// <summary>The claim signature and bindings validated, with only tolerated failures such as an untrusted signer.</summary>
    Valid,

    /// <summary>At least one validation failure invalidates the manifest or the asset binding.</summary>
    Invalid,
}

/// <summary>
/// Whether the signing credential of the active manifest is trusted.
/// </summary>
public enum TrustStatus
{
    /// <summary>No trust outcome was reported, for example because <c>verify.verify_trust</c> is disabled.</summary>
    NotChecked,

    /// <summary>The validator reported <c>signingCredential.trusted</c> and no signing credential failure.</summary>
    Trusted,

    /// <summary>The validator reported a signing credential failure, such as <c>signingCredential.untrusted</c>.</summary>
    Untrusted,
}

/// <summary>
/// The result of verifying an asset, derived from the validation results reported by the SDK.
/// </summary>
/// <remarks>
/// Integrity and trust are reported separately and are never inferred from the presence of a manifest
/// or the absence of failures. I/O, unsupported-format and resolver errors are thrown as exceptions
/// rather than reported as an unsigned asset.
/// </remarks>
public sealed class VerificationResult
{
    private const string SigningCredentialPrefix = "signingCredential.";
    private const string SigningCredentialTrusted = "signingCredential.trusted";
    private const string CawgPrefix = "cawg.";

    private static readonly JsonSerializerOptions ValidationOptions = CreateValidationOptions();

    private readonly Lazy<ManifestStore?> store;

    private VerificationResult(
        VerificationStatus status,
        IntegrityStatus integrity,
        TrustStatus trust,
        string? json,
        string? activeManifestLabel,
        ValidationState? validationState,
        ValidationResults? validationResults,
        bool isEmbedded,
        Uri? remoteUrl,
        string? message)
    {
        Status = status;
        Integrity = integrity;
        Trust = trust;
        Json = json;
        ActiveManifestLabel = activeManifestLabel;
        ValidationState = validationState;
        ValidationResults = validationResults;
        IsEmbedded = isEmbedded;
        RemoteUrl = remoteUrl;
        Message = message;

        var activeManifest = validationResults?.ActiveManifest;
        Successes = activeManifest?.Success ?? [];
        Informational = activeManifest?.Informational ?? [];
        Failures = activeManifest?.Failure ?? [];
        IngredientDeltas = validationResults?.IngredientDeltas ?? [];

        store = new Lazy<ManifestStore?>(() => json?.FromJson<ManifestStore>());
    }

    /// <summary>The overall outcome, combining <see cref="Integrity"/> and <see cref="Trust"/>.</summary>
    public VerificationStatus Status { get; }

    /// <summary>Whether the manifest and the asset are unchanged since signing.</summary>
    public IntegrityStatus Integrity { get; }

    /// <summary>Whether the signing credential is trusted, independent of <see cref="Integrity"/>.</summary>
    public TrustStatus Trust { get; }

    /// <summary><see langword="true"/> when the asset has a C2PA manifest.</summary>
    public bool HasManifest => Status != VerificationStatus.Unsigned;

    /// <summary>The label of the active manifest, or <see langword="null"/> when the asset is unsigned.</summary>
    public string? ActiveManifestLabel { get; }

    /// <summary>The active manifest, parsed on first access.</summary>
    public Manifest? ActiveManifest =>
        ActiveManifestLabel is { } label && Store?.Manifests?.TryGetValue(label, out var manifest) == true ? manifest : null;

    /// <summary>The full manifest store, parsed on first access.</summary>
    public ManifestStore? Store => store.Value;

    /// <summary>The manifest store JSON reported by the SDK, or <see langword="null"/> when the asset is unsigned.</summary>
    public string? Json { get; }

    /// <summary>The validation state reported by the SDK.</summary>
    public ValidationState? ValidationState { get; }

    /// <summary>The validation results reported by the SDK.</summary>
    public ValidationResults? ValidationResults { get; }

    /// <summary>Success codes for the active manifest.</summary>
    public IReadOnlyList<ValidationStatus> Successes { get; }

    /// <summary>Informational codes for the active manifest.</summary>
    public IReadOnlyList<ValidationStatus> Informational { get; }

    /// <summary>Failure codes for the active manifest.</summary>
    public IReadOnlyList<ValidationStatus> Failures { get; }

    /// <summary>Validation deltas for ingredients of the active manifest.</summary>
    public IReadOnlyList<IngredientDeltaValidationResult> IngredientDeltas { get; }

    /// <summary><see langword="true"/> when the manifest is embedded in the asset.</summary>
    public bool IsEmbedded { get; }

    /// <summary>The remote manifest URL, if the asset references one.</summary>
    public Uri? RemoteUrl { get; }

    /// <summary>The SDK message explaining why the asset is unsigned, if it is.</summary>
    public string? Message { get; }

    internal static VerificationResult Unsigned(string message) =>
        new(VerificationStatus.Unsigned, IntegrityStatus.NotChecked, TrustStatus.NotChecked,
            null, null, null, null, false, null, message);

    internal static VerificationResult FromJson(string json, bool isEmbedded, Uri? remoteUrl)
    {
        string? label;
        ValidationState? state;
        ValidationResults? results;
        using (var document = JsonDocument.Parse(json))
        {
            var root = document.RootElement;
            label = TryGetProperty(root, "active_manifest", JsonValueKind.String)?.GetString();
            state = TryGetProperty(root, "validation_state", JsonValueKind.String)?.Deserialize<ValidationState>(ValidationOptions);
            results = TryGetProperty(root, "validation_results", JsonValueKind.Object)?.Deserialize<ValidationResults>(ValidationOptions);
        }

        var activeManifest = results?.ActiveManifest;
        var successes = activeManifest?.Success ?? [];
        var informational = activeManifest?.Informational ?? [];
        var failures = activeManifest?.Failure ?? [];

        // The SDK reports a validation state even when it skipped verification after reading, and it still
        // validates CAWG identity assertions in that case, so integrity is only reported when the claim
        // itself produced validation codes.
        var claimValidated = successes.Concat(informational).Concat(failures).Any(s => !IsCawgCode(s.Code));
        var integrity = !claimValidated || state == null
            ? IntegrityStatus.NotChecked
            : state is Schema.Reader.ValidationState.Valid or Schema.Reader.ValidationState.Trusted
                ? IntegrityStatus.Valid
                : IntegrityStatus.Invalid;

        var trust = failures.Any(s => s.Code?.StartsWith(SigningCredentialPrefix, StringComparison.Ordinal) == true)
            ? TrustStatus.Untrusted
            : successes.Any(s => s.Code == SigningCredentialTrusted)
                ? TrustStatus.Trusted
                : TrustStatus.NotChecked;

        var status = integrity switch
        {
            IntegrityStatus.NotChecked => VerificationStatus.NotVerified,
            IntegrityStatus.Invalid => VerificationStatus.Invalid,
            _ when trust == TrustStatus.Trusted && state == Schema.Reader.ValidationState.Trusted => VerificationStatus.Trusted,
            _ => VerificationStatus.Valid,
        };

        return new(status, integrity, trust, json, label, state, results, isEmbedded, remoteUrl, null);
    }

    private static bool IsCawgCode(string? code) => code?.StartsWith(CawgPrefix, StringComparison.Ordinal) == true;

    private static JsonElement? TryGetProperty(JsonElement element, string name, JsonValueKind kind) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == kind ? value : null;

    private static JsonSerializerOptions CreateValidationOptions()
    {
        // Validation results can gain fields in newer SDK versions; they must not make verification fail.
        var options = JsonExtensions.JsonSerializerOptions(indented: false);
        options.UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip;
        return options;
    }
}

public sealed partial class Reader
{
    private const string NoManifestMessage = "no JUMBF data found";

    /// <summary>
    /// Verifies the C2PA provenance of a file.
    /// </summary>
    /// <param name="context">The context whose settings, such as trust anchors, control verification.</param>
    /// <param name="path">The file to verify.</param>
    /// <param name="format">The media type. If null, it is inferred from the file extension.</param>
    /// <param name="progress">Receives progress reports on the calling thread while the asset is read and verified.</param>
    /// <param name="cancellationToken">Cancels verification.</param>
    /// <returns>The verification result. An asset without a manifest returns <see cref="VerificationStatus.Unsigned"/>.</returns>
    /// <exception cref="IOException">The file could not be opened, for example <see cref="FileNotFoundException"/>.</exception>
    /// <exception cref="UnauthorizedAccessException">The file could not be opened because access was denied.</exception>
    /// <exception cref="C2paException">The asset could not be parsed, its format is not supported, or a remote manifest could not be resolved.</exception>
    /// <exception cref="OperationCanceledException">
    /// Verification was canceled by <paramref name="cancellationToken"/> or <see cref="Context.Cancel"/>. A token canceled
    /// before the call starts throws before the file is opened.
    /// </exception>
    public static VerificationResult Verify(Context context, string path, string? format = null, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull((object)context, nameof(context));
        ArgumentNullException.ThrowIfNull(path);
        Operation.ThrowIfCanceled(context.State, cancellationToken);
        using var stream = File.OpenRead(path);
        return Verify(context, stream, format ?? path.GetMimeType(), progress, cancellationToken);
    }

    /// <summary>
    /// Verifies the C2PA provenance of a stream.
    /// </summary>
    /// <param name="context">The context whose settings, such as trust anchors, control verification.</param>
    /// <param name="stream">The asset to verify. It must be readable and seekable, and is not disposed.</param>
    /// <param name="format">The media type of the asset, for example <c>image/jpeg</c>.</param>
    /// <param name="progress">Receives progress reports on the calling thread while the asset is read and verified.</param>
    /// <param name="cancellationToken">Cancels verification.</param>
    /// <returns>The verification result. An asset without a manifest returns <see cref="VerificationStatus.Unsigned"/>.</returns>
    /// <exception cref="C2paException">The asset could not be read or parsed, its format is not supported, or a remote manifest could not be resolved.</exception>
    /// <exception cref="OperationCanceledException">Verification was canceled by <paramref name="cancellationToken"/> or <see cref="Context.Cancel"/>.</exception>
    public static VerificationResult Verify(Context context, Stream stream, string format, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull((object)context, nameof(context));
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(format);

        var start = stream.Position;
        using var reader = new Reader(context);
        try
        {
            reader.WithStream(stream, format, progress, cancellationToken);
        }
        catch (C2paException ex) when (IsNoManifest(ex))
        {
            ThrowIfRemoteManifestWasEmpty(stream, start, format, cancellationToken);
            return VerificationResult.Unsigned(ex.Message);
        }
        return reader.GetVerificationResult();
    }

    /// <summary>
    /// Gets the verification result for the asset this reader was configured with.
    /// </summary>
    public VerificationResult GetVerificationResult() => VerificationResult.FromJson(Json, IsEmbedded, RemoteUrl);

    // ClaimMissing is also reported as ManifestNotFound, but it means a manifest store is present and broken.
    private static bool IsNoManifest(C2paException exception) =>
        exception.Type.TrimEnd(':') == "ManifestNotFound" &&
        exception.Message.EndsWith(NoManifestMessage, StringComparison.Ordinal);

    // The SDK reports an empty remote manifest response as "no JUMBF data found". Reading again with remote
    // fetching disabled distinguishes that from an asset that has no manifest at all.
    private static void ThrowIfRemoteManifestWasEmpty(Stream stream, long start, string format, CancellationToken cancellationToken)
    {
        using var contextBuilder = new ContextBuilder();
        contextBuilder.SetSettings("""{"verify":{"remote_manifest_fetch":false}}""");
        using var context = contextBuilder.Build();
        using var reader = new Reader(context);
        stream.Position = start;
        try
        {
            reader.WithStream(stream, format, cancellationToken: cancellationToken);
        }
        catch (C2paException ex) when (ex.Type.TrimEnd(':') == "Remote")
        {
            throw new C2paException(ex.Type, $"{ex.Message}: the remote manifest response was empty");
        }
        catch (C2paException)
        {
        }
    }
}