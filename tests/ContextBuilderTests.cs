// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace ContentAuthenticity.Tests;

public class ContextBuilderTests
{
    [Fact]
    public void Build_TransfersSavedHandlesAndProgressDispatcherToContext()
    {
        using var builder = new ContextBuilder();
        using var signerImpl = new TestSigner();
        using var signer = new Signer(signerImpl);
        using var resolver = new HttpResolver(new HttpClient());

        builder.SetSigner(signer);
        builder.SetHttpResolver(resolver);

        var builderHandlesBeforeBuild = GetHandles(builder);
        Assert.Equal(2, builderHandlesBeforeBuild.Count);

        using var context = builder.Build();

        var builderHandlesAfterBuild = GetHandles(builder);
        Assert.Empty(builderHandlesAfterBuild);

        var contextHandles = GetHandles(context);
        Assert.Equal(3, contextHandles.Count);
        Assert.Contains(contextHandles, handle => handle.IsAllocated && ReferenceEquals(handle.Target, signerImpl));
        Assert.Contains(contextHandles, IsResolverHandle);
        Assert.Contains(contextHandles, handle => handle.IsAllocated && handle.Target is ContextState);
    }

    [Fact]
    public void ProgressDispatcher_RemainsAliveAfterBuilderIsDisposed()
    {
        var progressCalls = 0;
        var inputPath = Path.Combine(AppContext.BaseDirectory, "basic-signed.pdf");
        Assert.True(File.Exists(inputPath), $"Missing test fixture: {inputPath}");

        using var builder = new ContextBuilder();
        using var context = builder.Build();
        builder.Dispose();
        GC.Collect();
        GC.WaitForPendingFinalizers();

        Assert.Empty(GetHandles(builder));
        Assert.Contains(GetHandles(context), handle => handle.IsAllocated && handle.Target is ContextState);

        var exception = Record.Exception(() =>
        {
            using var reader = new Reader(context).WithFile(inputPath, progress: new SyncProgress<OperationProgress>(_ => progressCalls++));
            _ = reader.Json;
        });

        Assert.True(exception == null || exception is C2paException);
        Assert.True(progressCalls > 0);
    }

    [Fact]
    public void SetSigner_AndResolver_MoveTheirHandlesIntoBuilder()
    {
        using var builder = new ContextBuilder();
        using var signerImpl = new TestSigner();
        using var signer = new Signer(signerImpl);
        using var resolver = new HttpResolver(new HttpClient());

        builder.SetSigner(signer);
        builder.SetHttpResolver(resolver);

        var builderHandles = GetHandles(builder);
        Assert.Equal(2, builderHandles.Count);
        Assert.Contains(builderHandles, handle => handle.IsAllocated && ReferenceEquals(handle.Target, signerImpl));
        Assert.Contains(builderHandles, IsResolverHandle);

        var signerHandles = GetSignerHandles(signer);
        Assert.Empty(signerHandles);
    }

    private static GCHandleCollection GetHandles(object instance)
    {
        var field = instance.GetType().GetField("handles", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        return Assert.IsType<GCHandleCollection>(field!.GetValue(instance));
    }

    private static GCHandleCollection GetSignerHandles(Signer signer)
    {
        var field = typeof(Signer).GetField("handles", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        return Assert.IsType<GCHandleCollection>(field!.GetValue(signer));
    }

    private static bool IsResolverHandle(GCHandle handle)
    {
        return handle.IsAllocated && handle.Target?.GetType().Name == "C2paHttpResolver";
    }

    private sealed class TestSigner : ICallbackSigner, IDisposable
    {
        private readonly RSA key;

        public TestSigner()
        {
            var keyPath = Path.Combine(AppContext.BaseDirectory, "certs", "rs256.pem");
            var certPath = Path.Combine(AppContext.BaseDirectory, "certs", "rs256.pub");

            Certs = File.ReadAllText(certPath);
            key = RSA.Create();
            key.ImportFromPem(File.ReadAllText(keyPath));
        }

        public SigningAlg Alg => SigningAlg.Ps256;

        public string Certs { get; }

        public Uri? TimeAuthorityUrl => null;

        public int Sign(ReadOnlySpan<byte> data, Span<byte> hash)
        {
            var signature = key.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
            signature.CopyTo(hash);
            return signature.Length;
        }

        public void Dispose()
        {
            key.Dispose();
        }
    }
}