// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using Azure;
using Azure.CodeSigning;
using Azure.CodeSigning.Models;
using Azure.Core;
using ContentAuthenticity;
using ContentAuthenticity.Bindings;
using Moq;
using System.Text;
using Xunit;

namespace C2paSample.Tests;

public class TrustedSignerTests
{
    private const string Account = "account";
    private const string Profile = "profile";

    // FIPS 180 test vectors for "The quick brown fox jumps over the lazy dog".
    private static readonly byte[] KnownInput = Encoding.ASCII.GetBytes("The quick brown fox jumps over the lazy dog");

    public static TheoryData<SigningAlg, string, string> SupportedAlgorithms => new()
    {
        { SigningAlg.Ps256, "PS256", "d7a8fbb307d7809469ca9abcb0082e4f8d5651e46d3cdb762d02d0bf37c9e592" },
        { SigningAlg.Ps384, "PS384", "ca737f1014a48f4c0b6dd43cb177b0afd9e5169367544c494011e3317dbf9a509cb1e5dc1e85a941bbee3d7f2afbc9b1" },
        { SigningAlg.Ps512, "PS512", "07e547d9586f6a73f73fbac0435ed76951218fb7d0c8d788a309d785436bbb642e93a252a954f23912547d1e8a3b5ed6e1bfd7097821233fa0538f3db854fee6" },
    };

    [Theory]
    [MemberData(nameof(SupportedAlgorithms))]
    public void Sign_RequestsTheDigestOfTheConfiguredAlgorithm(SigningAlg algorithm, string expectedAlgorithm, string expectedDigest)
    {
        byte[] signature = [1, 2, 3, 4, 5];
        var requests = new List<SignRequest>();
        var client = MockClient(requests, signature);
        var signer = new TrustedSigner(Configuration(algorithm), () => client.Object);
        var buffer = new byte[16];

        var written = signer.Sign(KnownInput, buffer);

        var request = Assert.Single(requests);
        Assert.Equal(expectedAlgorithm, request.SignatureAlgorithm.ToString());
        Assert.Equal(expectedDigest, Convert.ToHexStringLower(request.Digest));
        Assert.Equal(signature.Length, written);
        Assert.Equal(signature, buffer[..written]);
        Assert.Equal(algorithm, signer.Alg);
    }

    [Theory]
    [InlineData(SigningAlg.Es256)]
    [InlineData(SigningAlg.Es384)]
    [InlineData(SigningAlg.Es512)]
    [InlineData(SigningAlg.Ed25519)]
    public void Constructor_UnsupportedAlgorithm_ThrowsWithoutContactingTheService(SigningAlg algorithm)
    {
        var credential = new Mock<TokenCredential>(MockBehavior.Strict);

        var exception = Assert.Throws<NotSupportedException>(() => new TrustedSigner(credential.Object, Configuration(algorithm)));

        Assert.Equal(
            $"The algorithm {algorithm} is not supported. Azure Artifact Signing certificate profiles use RSA keys; use Ps256, Ps384 or Ps512.",
            exception.Message);
        credential.VerifyNoOtherCalls();
    }

    [Fact]
    public void Constructor_UnsupportedAlgorithm_DoesNotCreateAClient()
    {
        var created = false;

        Assert.Throws<NotSupportedException>(() => new TrustedSigner(Configuration(SigningAlg.Es256), () =>
        {
            created = true;
            return new Mock<CertificateProfileClient>(MockBehavior.Strict).Object;
        }));

        Assert.False(created);
    }

    [Fact]
    public void Sign_SignatureLargerThanBuffer_Throws()
    {
        var client = MockClient([], new byte[8]);
        var signer = new TrustedSigner(Configuration(SigningAlg.Ps256), () => client.Object);

        var exception = Assert.Throws<InvalidOperationException>(() => signer.Sign(KnownInput, new byte[4]));

        Assert.Equal("The 8-byte signature does not fit the 4-byte buffer.", exception.Message);
    }

    private static TrustedSignerConfiguration Configuration(SigningAlg algorithm) => new()
    {
        EndpointUri = "https://example.invalid/",
        AccountName = Account,
        CertificateProfile = Profile,
        Algorithm = algorithm,
    };

    private static Mock<CertificateProfileClient> MockClient(List<SignRequest> requests, byte[] signature)
    {
        var operation = new Mock<CertificateProfileSignOperation>(MockBehavior.Strict);
        operation
            .Setup(o => o.WaitForCompletion(It.IsAny<CancellationToken>()))
            .Returns(Response.FromValue(new SignStatus(Guid.NewGuid(), Status.Succeeded, signature, []), Mock.Of<Response>()));

        var client = new Mock<CertificateProfileClient>(MockBehavior.Strict);
        client
            .Setup(c => c.StartSign(Account, Profile, It.IsAny<SignRequest>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback((string _, string _, SignRequest request, string _, string _, string _, CancellationToken _) => requests.Add(request))
            .Returns(operation.Object);
        return client;
    }
}