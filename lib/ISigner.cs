// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using System.Buffers;

namespace ContentAuthenticity;

public interface ISigner
{
    public SigningAlg Alg { get; }

    public string Certs { get; }

    public Uri? TimeAuthorityUrl { get; }

    /// <summary>
    /// DER-encoded OCSP responses in certificate-chain order, starting with the
    /// signing certificate. Callers are responsible for fetching and refreshing them.
    /// </summary>
    public IReadOnlyList<byte[]>? OcspResponses => null;
}

public interface ICallbackSigner : ISigner
{
    int Sign(ReadOnlySpan<byte> data, Span<byte> hash);
}

/// <summary>
/// Produces a CAWG identity credential from a CBOR-encoded signer payload.
/// Implementations must remain usable from the signing thread while the context lives.
/// </summary>
public interface ICredentialHolder
{
    /// <summary>The CAWG signature type, such as cawg.identity_claims_aggregation.</summary>
    string SignatureType { get; }

    /// <summary>The positive maximum byte count of the returned credential signature.</summary>
    int ReserveSize { get; }

    /// <summary>
    /// Writes the credential signature and returns its byte count, or a negative
    /// value on failure. The count must not exceed the supplied buffer length.
    /// </summary>
    int Sign(ReadOnlySpan<byte> signerPayload, Span<byte> signature);
}

/// <summary>
/// Inline signer material used to create a native signer without a managed
/// callback.
/// </summary>
public readonly record struct SignerInfo(
    SigningAlg Alg,
    string Certs,
    string PrivateKey,
    Uri? TimeAuthorityUrl = null) : ISigner
{
    /// <inheritdoc />
    public IReadOnlyList<byte[]>? OcspResponses { get; init; }
}

/// <summary>Configures C2PA claim signing and optional CAWG identity assertions.</summary>
public readonly record struct SigningOptions
{
    /// <summary>The signer for the C2PA claim.</summary>
    public required ISigner C2paSigner { get; init; }

    /// <summary>An optional signer for a CAWG X.509 identity assertion.</summary>
    public ISigner? IdentitySigner { get; init; }

    /// <summary>Assertion labels referenced by the identity assertions.</summary>
    public IReadOnlyList<string>? ReferencedAssertions { get; init; }

    /// <summary>Roles attributed to the identity assertion's named actor.</summary>
    public IReadOnlyList<string>? Roles { get; init; }

    /// <summary>
    /// An optional callback-backed identity credential, emitted in addition to
    /// the X.509 identity assertion when IdentitySigner is also supplied.
    /// </summary>
    public ICredentialHolder? CredentialHolder { get; init; }
}

/// <summary>
/// A signer backed by a <see cref="Task"/>-based signing API, such as a remote key service.
/// </summary>
/// <remarks>
/// The native SDK signs synchronously, so this is a blocking bridge, not asynchronous signing. The default
/// <see cref="ICallbackSigner.Sign"/> implementation starts <see cref="SignAsync"/> on the thread pool and blocks the
/// signing thread until the task completes. Starting it on the thread pool means an <see langword="await"/> inside
/// <see cref="SignAsync"/> doesn't deadlock on a captured <see cref="SynchronizationContext"/>.
/// </remarks>
public interface IAsyncSigner : ICallbackSigner
{
    /// <summary>Signs <paramref name="data"/> and returns the signature.</summary>
    /// <param name="data">The bytes to sign. They are valid only until the returned task completes.</param>
    /// <param name="cancellationToken">The cancellation token of the signing operation.</param>
    Task<ReadOnlyMemory<byte>> SignAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken);

    int ICallbackSigner.Sign(ReadOnlySpan<byte> data, Span<byte> hash)
    {
        var cancellationToken = Operation.CurrentToken;
        var pool = ArrayPool<byte>.Shared;
        var rented = pool.Rent(data.Length);
        try
        {
            data.CopyTo(rented);
            var input = rented.AsMemory(0, data.Length);
            var output = Task.Run(() => SignAsync(input, cancellationToken)).GetAwaiter().GetResult();
            output.Span.CopyTo(hash);
            return output.Length;
        }
        finally
        {
            pool.Return(rented);
        }
    }
}