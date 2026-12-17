// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using Azure.CodeSigning;
using Azure.CodeSigning.Models;
using Azure.Core;
using ContentAuthenticity;
using ContentAuthenticity.Bindings;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace C2paSample;

class TrustedSignerConfiguration
{
    public required string EndpointUri { get; init; }

    public required string AccountName { get; init; }

    public required string CertificateProfile { get; init; }

    public SigningAlg Algorithm { get; init; }

    public Uri? TimeAuthorityUrl { get; init; }
}

class TrustedSigner : ICallbackSigner
{
    private readonly TrustedSignerConfiguration _config;
    private readonly CertificateProfileClient _client;
    private readonly SignatureAlgorithm _signatureAlgorithm;
    private readonly HashAlgorithmName _digestAlgorithm;

    public TrustedSigner(TokenCredential credential, TrustedSignerConfiguration config)
        : this(config, () => new CertificateProfileClient(credential, new Uri(config.EndpointUri)))
    {
    }

    internal TrustedSigner(TrustedSignerConfiguration config, Func<CertificateProfileClient> createClient)
    {
        (_signatureAlgorithm, _digestAlgorithm) = GetSigningAlgorithms(config.Algorithm);
        _config = config;
        _client = createClient();
    }

    public int Sign(ReadOnlySpan<byte> data, Span<byte> hash)
    {
        byte[] digest = CryptographicOperations.HashData(_digestAlgorithm, data);

        SignRequest req = new(_signatureAlgorithm, digest);
        CertificateProfileSignOperation operation = _client.StartSign(_config.AccountName, _config.CertificateProfile, req);
        SignStatus status = operation.WaitForCompletion();
        if (status.Signature.Length > hash.Length)
            throw new InvalidOperationException($"The {status.Signature.Length}-byte signature does not fit the {hash.Length}-byte buffer.");
        status.Signature.CopyTo(hash);

        return status.Signature.Length;
    }

    /// <summary>
    /// Maps a C2PA algorithm to the Azure Artifact Signing algorithm and the digest it signs.
    /// Artifact Signing certificate profiles hold RSA keys, so only the RSASSA-PSS variants are supported.
    /// </summary>
    internal static (SignatureAlgorithm Signature, HashAlgorithmName Digest) GetSigningAlgorithms(SigningAlg algorithm)
    {
        return algorithm switch
        {
            SigningAlg.Ps256 => (SignatureAlgorithm.PS256, HashAlgorithmName.SHA256),
            SigningAlg.Ps384 => (SignatureAlgorithm.PS384, HashAlgorithmName.SHA384),
            SigningAlg.Ps512 => (SignatureAlgorithm.PS512, HashAlgorithmName.SHA512),
            _ => throw new NotSupportedException(
                $"The algorithm {algorithm} is not supported. Azure Artifact Signing certificate profiles use RSA keys; use Ps256, Ps384 or Ps512."),
        };
    }

    public string GetCertificates()
    {
        using Stream stream = _client.GetSignCertificateChain(_config.AccountName, _config.CertificateProfile);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes, 0, bytes.Length);
        var cms = new SignedCms();
        cms.Decode(bytes);
        var certCollection = cms.Certificates;
        List<X509Certificate2> sortedCerts;
        if (certCollection.Count == 1)
        {
            // Special case: single certificate in chain
            sortedCerts = certCollection.Cast<X509Certificate2>().ToList();
        }
        else
        {
            // Build hash tables for O(1) lookup by subject and issuer names
            var certsBySubject = certCollection.Cast<X509Certificate2>()
                .ToDictionary(cert => cert.SubjectName.Name, cert => cert);
            var certsByIssuer = certCollection.Cast<X509Certificate2>()
                .GroupBy(cert => cert.IssuerName.Name)
                .ToDictionary(g => g.Key, g => g.ToList());

            // Find leaf certificate (no other cert has this as issuer, excluding self-signed)
            var leafCert = certCollection.Cast<X509Certificate2>()
                .FirstOrDefault(cert => cert.SubjectName.Name != cert.IssuerName.Name &&
                                   !certsByIssuer.ContainsKey(cert.SubjectName.Name));
            // Build chain in single pass following issuer links
            sortedCerts = new List<X509Certificate2>();
            var currentCert = leafCert;

            while (currentCert != null && currentCert.SubjectName.Name != currentCert.IssuerName.Name)
            {
                sortedCerts.Add(currentCert);
                certsBySubject.TryGetValue(currentCert.IssuerName.Name, out currentCert);
            }
        }

        StringBuilder builder = new();
        foreach (var cert in sortedCerts)
        {
            // Console.WriteLine("Subject = {0} Issuer = {1} Expiry = {2}", cert.Subject, cert.Issuer, cert.GetExpirationDateString());
            builder.AppendLine(cert.ExportCertificatePem());
        }

        return builder.ToString();
    }

    public SigningAlg Alg => _config.Algorithm;

    public string Certs => GetCertificates();

    public Uri? TimeAuthorityUrl => _config.TimeAuthorityUrl;
}