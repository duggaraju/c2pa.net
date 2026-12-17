// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using System.Reflection;

namespace ContentAuthenticity.Tests;

public class NativeLifetimeTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, name);

    [Fact]
    public void Context_DisposeTwice_LaterUseThrowsObjectDisposed()
    {
        var context = new Context();

        context.Dispose();
        context.Dispose();

        Assert.Throws<ObjectDisposedException>(context.Cancel);
        Assert.Throws<ObjectDisposedException>(() => new Reader(context));
        Assert.Throws<ObjectDisposedException>(() => new Builder(context));
    }

    [Fact]
    public void ReaderAndBuilder_DisposeTwice_LaterUseThrowsObjectDisposed()
    {
        using var context = new Context();
        var reader = new Reader(context);
        var builder = new Builder(context);

        reader.Dispose();
        reader.Dispose();
        builder.Dispose();
        builder.Dispose();

        Assert.Throws<ObjectDisposedException>(() => reader.Json);
        Assert.Throws<ObjectDisposedException>(() => reader.WithFile(Fixture("C.jpg")));
        Assert.Throws<ObjectDisposedException>(() => builder.WithDefinition("{}"));
        Assert.Throws<ObjectDisposedException>(() => builder.Sign(Stream.Null, Stream.Null, "image/jpeg"));
    }

    [Fact]
    public void Reader_AfterConsumingFailure_ThrowsObjectDisposed()
    {
        using var context = new Context();
        using var reader = new Reader(context);

        Assert.Throws<C2paException>(() => reader.WithFile(Fixture("no_manifest.jpg")));

        Assert.Throws<ObjectDisposedException>(() => reader.Json);
    }

    [Fact]
    public void SettingsAndStreamAdapter_DisposeTwice_LaterUseThrowsObjectDisposed()
    {
        var settings = new C2paSettings();
        settings.Dispose();
        settings.Dispose();
        Assert.Throws<ObjectDisposedException>(() => settings.SetValue("verify.verify_trust", "false"));

        var adapter = new StreamAdapter(new MemoryStream());
        adapter.Dispose();
        adapter.Dispose();
        Assert.Throws<ObjectDisposedException>(() => { unsafe { _ = (C2paStream*)adapter; } });
    }

    [Fact]
    public void ContextDisposedFirst_CallbacksStayAliveUntilLastReaderOrBuilderIsDisposed()
    {
        var progressCalls = 0;
        using var contextBuilder = new ContextBuilder();
        contextBuilder.SetProgressCallback((_, _, _) =>
        {
            Interlocked.Increment(ref progressCalls);
            return 1;
        });
        var context = contextBuilder.Build();
        var handles = GetContextHandles(context);
        var reader = new Reader(context);
        var builder = new Builder(context);

        context.Dispose();
        context.Dispose();

        Assert.NotEmpty(handles);
        reader.WithFile(Fixture("C.jpg"));
        Assert.True(Volatile.Read(ref progressCalls) > 0);

        reader.Dispose();
        reader.Dispose();
        Assert.NotEmpty(handles);
        Assert.All(handles, handle => Assert.True(handle.IsAllocated));

        builder.Dispose();
        builder.Dispose();
        Assert.Empty(handles);
    }

    [Fact]
    public void ReaderInitializationFailure_ReleasesContextLeaseOnce()
    {
        using var contextBuilder = new ContextBuilder();
        contextBuilder.SetProgressCallback((_, _, _) => 1);
        var context = contextBuilder.Build();
        var handles = GetContextHandles(context);
        var reader = new Reader(context);

        Assert.Throws<C2paException>(() => reader.WithFile(Fixture("no_manifest.jpg")));
        reader.Dispose();
        reader.Dispose();
        Assert.NotEmpty(handles);

        context.Dispose();
        Assert.Empty(handles);
    }

    [Theory]
    [InlineData(FaultingStream.Operation.Read)]
    [InlineData(FaultingStream.Operation.Seek)]
    public void Reader_StreamCallbackThrows_SurfacesOriginalException(FaultingStream.Operation operation)
    {
        using var context = new Context();
        using var reader = new Reader(context);
        using var stream = new FaultingStream(File.ReadAllBytes(Fixture("C.jpg")), operation);

        var exception = Assert.Throws<C2paException>(() => reader.WithStream(stream, "image/jpeg"));

        var cause = Assert.IsType<IOException>(exception.InnerException);
        Assert.Same(stream.Thrown, cause);
        Assert.Contains(cause.Message, exception.Message);
    }

    [Theory]
    [InlineData(FaultingStream.Operation.Write)]
    [InlineData(FaultingStream.Operation.Flush)]
    public void Builder_OutputStreamCallbackThrows_SurfacesOriginalException(FaultingStream.Operation operation)
    {
        using var context = new Context();
        using var builder = CreateBuilder(context);
        using var source = File.OpenRead(Fixture("no_manifest.jpg"));
        using var output = new FaultingStream([], operation);

        var exception = Assert.Throws<C2paException>(() => builder.Sign(source, output, "image/jpeg", CreateSignerInfo()));

        Assert.Same(output.Thrown, exception.InnerException);
    }

    [Fact]
    public void ProgressCallbackThrows_CancelsOperationAndSurfacesOriginalException()
    {
        var thrown = new InvalidOperationException("progress callback failed");
        using var contextBuilder = new ContextBuilder();
        contextBuilder.SetProgressCallback((_, _, _) => throw thrown);
        using var context = contextBuilder.Build();
        using var reader = new Reader(context);

        var exception = Assert.Throws<C2paException>(() => reader.WithFile(Fixture("C.jpg")));

        Assert.Same(thrown, exception.InnerException);
        Assert.Contains("operation cancelled", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ProgressCallbackThrowsWhileHashing_FailsReadInsteadOfReportingMismatch()
    {
        // The native SDK records a failure while hashing as a data-hash mismatch and reports success.
        var thrown = new InvalidOperationException("progress callback failed while hashing");
        using var contextBuilder = new ContextBuilder();
        contextBuilder.SetProgressCallback((phase, _, _) =>
            phase == C2paProgressPhase.VerifyingAssetHash ? throw thrown : 1);
        using var context = contextBuilder.Build();
        using var reader = new Reader(context);

        var exception = Assert.Throws<C2paException>(() => reader.WithFile(Fixture("C.jpg")));

        Assert.Same(thrown, exception.InnerException);
        Assert.Throws<ObjectDisposedException>(() => reader.Json);
    }

    [Fact]
    public void StreamReadThrowsWhileHashing_FailsReadInsteadOfReportingMismatch()
    {
        var hashing = false;
        using var contextBuilder = new ContextBuilder();
        contextBuilder.SetProgressCallback((phase, _, _) =>
        {
            hashing |= phase == C2paProgressPhase.VerifyingAssetHash;
            return 1;
        });
        using var context = contextBuilder.Build();
        using var reader = new Reader(context);
        using var stream = new FaultingStream(File.ReadAllBytes(Fixture("C.jpg")), FaultingStream.Operation.Read, () => hashing);

        var exception = Assert.Throws<C2paException>(() => reader.WithStream(stream, "image/jpeg"));

        Assert.True(hashing);
        Assert.Same(stream.Thrown, exception.InnerException);
        Assert.Throws<ObjectDisposedException>(() => reader.Json);
    }

    [Fact]
    public void IngredientReadThrowsWhileHashing_ReleasesBuilderInsteadOfKeepingIngredient()
    {
        var hashing = false;
        using var contextBuilder = new ContextBuilder();
        contextBuilder.SetProgressCallback((phase, _, _) =>
        {
            hashing |= phase == C2paProgressPhase.VerifyingAssetHash;
            return 1;
        });
        using var context = contextBuilder.Build();
        using var builder = CreateBuilder(context);
        using var ingredient = new FaultingStream(File.ReadAllBytes(Fixture("C.jpg")), FaultingStream.Operation.Read, () => hashing);

        var exception = Assert.Throws<C2paException>(() =>
            builder.AddIngredient("{\"title\":\"C.jpg\",\"relationship\":\"componentOf\"}", "image/jpeg", ingredient));

        Assert.True(hashing);
        Assert.Same(ingredient.Thrown, exception.InnerException);
        using var source = File.OpenRead(Fixture("no_manifest.jpg"));
        using var output = new MemoryStream();
        Assert.Throws<ObjectDisposedException>(() => builder.Sign(source, output, "image/jpeg", CreateSignerInfo()));
    }

    [Fact]
    public void CallbackSignerThrows_SurfacesOriginalException()
    {
        var thrown = new InvalidOperationException("signer failed");
        using var context = new Context();
        using var builder = CreateBuilder(context);
        using var source = File.OpenRead(Fixture("no_manifest.jpg"));
        using var output = new MemoryStream();

        var exception = Assert.Throws<C2paException>(() =>
            builder.Sign(source, output, "image/jpeg", new ThrowingSigner(thrown)));

        Assert.Same(thrown, exception.InnerException);
    }

    [Fact]
    public void FailedCallback_IsNotAttachedToLaterUnrelatedError()
    {
        using var context = new Context();
        using (var reader = new Reader(context))
        using (var stream = new FaultingStream(File.ReadAllBytes(Fixture("C.jpg")), FaultingStream.Operation.Read))
        {
            Assert.Throws<C2paException>(() => reader.WithStream(stream, "image/jpeg"));
        }

        using var builder = new Builder(context);
        var exception = Assert.Throws<C2paException>(() => builder.WithDefinition("{"));

        Assert.Null(exception.InnerException);
    }

    private static Builder CreateBuilder(Context context)
    {
        return new Builder(context).WithDefinition(new ManifestDefinition
        {
            Title = "Callback failure",
            Format = "image/jpeg",
            ClaimGeneratorInfo = [new ClaimGeneratorInfo { Name = "c2pa.net tests" }],
        });
    }

    private static SignerInfo CreateSignerInfo()
    {
        return new SignerInfo(
            SigningAlg.Ps256,
            File.ReadAllText(Fixture(Path.Combine("certs", "rs256.pub"))),
            File.ReadAllText(Fixture(Path.Combine("certs", "rs256.pem"))));
    }

    private static GCHandleCollection GetContextHandles(Context context)
    {
        var field = typeof(Context).GetField("handles", BindingFlags.Instance | BindingFlags.NonPublic);
        return Assert.IsType<GCHandleCollection>(field?.GetValue(context));
    }

    private sealed class ThrowingSigner(Exception exception) : ICallbackSigner
    {
        public SigningAlg Alg => SigningAlg.Ps256;

        public string Certs { get; } = File.ReadAllText(Fixture(Path.Combine("certs", "rs256.pub")));

        public Uri? TimeAuthorityUrl => null;

        public int Sign(ReadOnlySpan<byte> data, Span<byte> hash) => throw exception;
    }

    public sealed class FaultingStream : MemoryStream
    {
        public enum Operation
        {
            Read,
            Seek,
            Write,
            Flush,
        }

        private readonly Operation failOn;
        private readonly Func<bool> armed;

        public FaultingStream(byte[] contents, Operation failOn, Func<bool>? armed = null)
        {
            base.Write(contents, 0, contents.Length);
            base.Position = 0;
            this.failOn = failOn;
            this.armed = armed ?? (() => true);
        }

        public IOException? Thrown { get; private set; }

        // MemoryStream routes the span overloads of derived types to these array overloads.
        public override int Read(byte[] buffer, int offset, int count)
        {
            Fail(Operation.Read);
            return base.Read(buffer, offset, count);
        }

        public override long Seek(long offset, SeekOrigin loc)
        {
            Fail(Operation.Seek);
            return base.Seek(offset, loc);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Fail(Operation.Write);
            base.Write(buffer, offset, count);
        }

        public override void Flush()
        {
            Fail(Operation.Flush);
            base.Flush();
        }

        private void Fail(Operation operation)
        {
            if (operation == failOn && armed())
                throw Thrown ??= new IOException($"{operation} callback failed");
        }
    }
}