// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using ValidationState = ContentAuthenticity.Schema.Reader.ValidationState;

namespace ContentAuthenticity.Tests;

public class CancellationTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private const string IngredientLabel = "ingredient-1";

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, name);

    [Fact]
    public void Read_ReportsEveryPhaseAndCompletes()
    {
        var reports = new List<OperationProgress>();
        using var context = new Context();
        using var reader = new Reader(context);

        reader.WithFile(Fixture("C.jpg"), progress: new SyncProgress<OperationProgress>(reports.Add));

        Assert.Equal(
            [C2paProgressPhase.Reading, C2paProgressPhase.VerifyingManifest, C2paProgressPhase.VerifyingSignature, C2paProgressPhase.VerifyingAssetHash],
            reports.Select(report => report.Phase).Distinct());
        Assert.All(reports, report => Assert.InRange(report.Current, 1u, report.Total));
        Assert.Equal(1d, reports[^1].Fraction);
        Assert.NotEmpty(reader.Json);
    }

    [Fact]
    public void Read_PreCanceledToken_ThrowsWithoutStartingOrConsumingReader()
    {
        var reports = 0;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var context = new Context();
        using var reader = new Reader(context);

        var exception = Assert.Throws<OperationCanceledException>(() =>
            reader.WithFile(Fixture("C.jpg"), progress: new SyncProgress<OperationProgress>(_ => reports++), cancellationToken: cts.Token));

        Assert.Equal(cts.Token, exception.CancellationToken);
        Assert.Equal(0, reports);
        reader.WithFile(Fixture("C.jpg"));
        Assert.NotEmpty(reader.Json);
    }

    [Theory]
    [InlineData(C2paProgressPhase.Reading)]
    [InlineData(C2paProgressPhase.VerifyingSignature)]
    // The native SDK recovers from a stop request while hashing and reports success.
    [InlineData(C2paProgressPhase.VerifyingAssetHash)]
    public void Read_CanceledMidOperation_ThrowsWithTokenAndStopsReporting(C2paProgressPhase cancelAt)
    {
        var reports = new List<OperationProgress>();
        using var cts = new CancellationTokenSource();
        using var context = new Context();
        using var reader = new Reader(context);
        var progress = new SyncProgress<OperationProgress>(report =>
        {
            reports.Add(report);
            if (report.Phase == cancelAt)
                cts.Cancel();
        });

        var exception = Assert.Throws<OperationCanceledException>(() =>
            reader.WithFile(Fixture("C.jpg"), progress: progress, cancellationToken: cts.Token));

        Assert.Equal(cts.Token, exception.CancellationToken);
        Assert.IsType<C2paException>(exception.InnerException);
        Assert.Single(reports, report => report.Phase == cancelAt);
        Assert.Equal(cancelAt, reports[^1].Phase);
        Assert.Throws<ObjectDisposedException>(() => reader.Json);

        // A token cancels one operation; the context stays usable.
        Assert.False(context.IsCancellationRequested);
        using var next = new Reader(context).WithFile(Fixture("C.jpg"));
        Assert.NotEmpty(next.Json);
    }

    [Fact]
    public void ProgressReporterThrowsForUnrelatedToken_IsCallbackFailureNotCancellation()
    {
        using var unrelated = new CancellationTokenSource();
        unrelated.Cancel();
        var thrown = new OperationCanceledException(unrelated.Token);
        using var cts = new CancellationTokenSource();
        using var context = new Context();
        using var reader = new Reader(context);

        var exception = Assert.Throws<C2paException>(() =>
            reader.WithFile(Fixture("C.jpg"), progress: new SyncProgress<OperationProgress>(_ => throw thrown), cancellationToken: cts.Token));

        Assert.Same(thrown, exception.InnerException);
    }

    [Fact]
    public void ContextCancel_CancelsRunningAndLaterOperations()
    {
        using var context = new Context();
        using var reader = new Reader(context);

        var exception = Assert.Throws<OperationCanceledException>(() =>
            reader.WithFile(Fixture("C.jpg"), progress: new SyncProgress<OperationProgress>(_ => context.Cancel())));

        Assert.False(exception.CancellationToken.CanBeCanceled);
        Assert.True(context.IsCancellationRequested);

        var reports = 0;
        using var later = new Reader(context);
        Assert.Throws<OperationCanceledException>(() =>
            later.WithFile(Fixture("C.jpg"), progress: new SyncProgress<OperationProgress>(_ => reports++)));
        Assert.Equal(0, reports);

        using var builder = CreateBuilder(context);
        var output = Path.Combine(Path.GetTempPath(), $"c2pa-canceled-{Guid.NewGuid():N}.jpg");
        Assert.Throws<OperationCanceledException>(() =>
            builder.Sign(Fixture("no_manifest.jpg"), output, signer: CreateSignerInfo()));
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task CancelingOneOperation_DoesNotCancelConcurrentOperationOnSameContext()
    {
        using var context = new Context();
        using var otherStarted = new ManualResetEventSlim();
        using var canceled = new ManualResetEventSlim();
        using var otherResumed = new ManualResetEventSlim();
        var otherReports = new List<OperationProgress>();

        var other = Task.Factory.StartNew(() =>
        {
            using var reader = new Reader(context);
            reader.WithFile(Fixture("C.jpg"), progress: new SyncProgress<OperationProgress>(report =>
            {
                otherReports.Add(report);
                if (otherReports.Count > 1)
                {
                    otherResumed.Set();
                    return;
                }
                otherStarted.Set();
                if (!canceled.Wait(Timeout))
                    throw new TimeoutException("The operation on the test thread wasn't canceled.");
            }));
            return reader.Json;
        }, TaskCreationOptions.LongRunning);

        Assert.True(otherStarted.Wait(Timeout));
        using (var cts = new CancellationTokenSource())
        using (var reader = new Reader(context))
        {
            var progress = new SyncProgress<OperationProgress>(_ =>
            {
                cts.Cancel();
                canceled.Set();
                // The other operation reaches its next checkpoint while this canceled one is still running.
                otherResumed.Wait(Timeout);
            });
            Assert.Throws<OperationCanceledException>(() =>
                reader.WithFile(Fixture("C.jpg"), progress: progress, cancellationToken: cts.Token));
        }

        Assert.True(otherResumed.IsSet);
        Assert.NotEmpty(await other.WaitAsync(Timeout));
        Assert.Contains(otherReports, report => report.Phase == C2paProgressPhase.VerifyingAssetHash);
        Assert.False(context.IsCancellationRequested);
    }

    [Theory]
    [InlineData(C2paProgressPhase.Hashing)]
    [InlineData(C2paProgressPhase.Signing)]
    public void Sign_CanceledMidOperation_ThrowsWithTokenAndBuilderCanSignAgain(C2paProgressPhase cancelAt)
    {
        using var cts = new CancellationTokenSource();
        using var context = new Context();
        using var builder = CreateBuilder(context);
        var progress = new SyncProgress<OperationProgress>(report =>
        {
            if (report.Phase == cancelAt)
                cts.Cancel();
        });

        using (var source = File.OpenRead(Fixture("no_manifest.jpg")))
        using (var output = new MemoryStream())
        {
            var exception = Assert.Throws<OperationCanceledException>(() =>
                builder.Sign(source, output, "image/jpeg", CreateSignerInfo(), progress, cts.Token));
            Assert.Equal(cts.Token, exception.CancellationToken);
        }

        using (var source = File.OpenRead(Fixture("no_manifest.jpg")))
        using (var output = new MemoryStream())
        {
            builder.Sign(source, output, "image/jpeg", CreateSignerInfo());
            output.Position = 0;
            using var reader = new Reader(context).WithStream(output, "image/jpeg");
            Assert.Equal(ValidationState.Valid, reader.Store.ValidationState);
        }
    }

    [Theory]
    [InlineData(C2paProgressPhase.Hashing)]
    [InlineData(C2paProgressPhase.Signing)]
    public void SignFile_CanceledMidOperation_LeavesExistingOutputUnchanged(C2paProgressPhase cancelAt)
    {
        var directory = Directory.CreateTempSubdirectory("c2pa-cancel-").FullName;
        try
        {
            var output = Path.Combine(directory, "output.jpg");
            byte[] existing = [1, 2, 3];
            File.WriteAllBytes(output, existing);
            using var cts = new CancellationTokenSource();
            using var context = new Context();
            using var builder = CreateBuilder(context);
            var progress = new SyncProgress<OperationProgress>(report =>
            {
                if (report.Phase == cancelAt)
                    cts.Cancel();
            });

            Assert.Throws<OperationCanceledException>(() =>
                builder.Sign(Fixture("no_manifest.jpg"), output, signer: CreateSignerInfo(), overwrite: true, progress: progress, cancellationToken: cts.Token));

            Assert.Equal(existing, File.ReadAllBytes(output));
            Assert.Equal(["output.jpg"], Directory.GetFiles(directory).Select(Path.GetFileName));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ArchiveOperations_HonorContextCancel()
    {
        using var context = CreateArchiveContext();
        using var builder = CreateBuilderWithIngredient(context);
        var archive = new MemoryStream();
        builder.ToArchive(archive);
        var ingredientArchive = new MemoryStream();
        builder.WriteIngredientToArchive(IngredientLabel, ingredientArchive);
        using var loading = new Builder(context);
        using var adding = CreateBuilder(context);

        context.Cancel();

        archive.Position = 0;
        ingredientArchive.Position = 0;
        Assert.Throws<OperationCanceledException>(() => builder.ToArchive(new MemoryStream()));
        Assert.Throws<OperationCanceledException>(() => builder.WriteIngredientToArchive(IngredientLabel, new MemoryStream()));
        Assert.Throws<OperationCanceledException>(() => loading.WithArchive(archive));
        Assert.Throws<OperationCanceledException>(() => adding.AddIngredientFromArchive(ingredientArchive));
        Assert.False(loading.IsDisposed);
        Assert.False(adding.IsDisposed);
    }

    [Fact]
    public void ArchiveOperations_CanceledMidOperation_ReleaseBuilderOnlyWhenItsStateChanged()
    {
        using var context = CreateArchiveContext();
        using var builder = CreateBuilderWithIngredient(context);
        var ingredientArchive = new MemoryStream();
        builder.WriteIngredientToArchive(IngredientLabel, ingredientArchive);

        using (var cts = new CancellationTokenSource())
        {
            var exception = Assert.Throws<OperationCanceledException>(() =>
                builder.ToArchive(new MemoryStream(), new SyncProgress<OperationProgress>(_ => cts.Cancel()), cts.Token));
            Assert.Equal(cts.Token, exception.CancellationToken);
        }
        var archive = new MemoryStream();
        builder.ToArchive(archive);
        Assert.NotEqual(0, archive.Length);

        using (var cts = new CancellationTokenSource())
        using (var adding = CreateBuilder(context))
        {
            ingredientArchive.Position = 0;
            var exception = Assert.Throws<OperationCanceledException>(() =>
                adding.AddIngredientFromArchive(ingredientArchive, new SyncProgress<OperationProgress>(_ => cts.Cancel()), cts.Token));
            Assert.Equal(cts.Token, exception.CancellationToken);
            Assert.True(adding.IsDisposed);
        }
    }

    [Fact]
    public void AsyncSigner_ReceivesOperationTokenAndCanCancel()
    {
        using var cts = new CancellationTokenSource();
        var signer = new CancelingAsyncSigner(cts);
        using var context = new Context();
        using var builder = CreateBuilder(context);
        using var source = File.OpenRead(Fixture("no_manifest.jpg"));
        using var output = new MemoryStream();

        var exception = Assert.Throws<OperationCanceledException>(() =>
            builder.Sign(source, output, "image/jpeg", signer, cancellationToken: cts.Token));

        Assert.Equal(cts.Token, signer.Token);
        Assert.Equal(cts.Token, exception.CancellationToken);
    }

    [Fact]
    public void HttpResolver_ReceivesOperationTokenAndCanCancel()
    {
        var asset = SignWithRemoteManifest(new Uri("https://example.test/manifest.c2pa"), out var manifest);
        using var cts = new CancellationTokenSource();

        var recording = new StubResolver(_ => new HttpResolverResponse { Status = 200, Body = manifest });
        using (var context = BuildContext(recording))
        using (var reader = new Reader(context).WithStream(new MemoryStream(asset), "image/jpeg", cancellationToken: cts.Token))
        {
            Assert.Equal(cts.Token, recording.Token);
            Assert.False(reader.IsEmbedded);
            Assert.Equal(ValidationState.Valid, reader.Store.ValidationState);
        }

        var canceling = new StubResolver(token =>
        {
            cts.Cancel();
            token.ThrowIfCancellationRequested();
            return new HttpResolverResponse { Status = 500 };
        });
        using (var context = BuildContext(canceling))
        using (var reader = new Reader(context))
        {
            var exception = Assert.Throws<OperationCanceledException>(() =>
                reader.WithStream(new MemoryStream(asset), "image/jpeg", cancellationToken: cts.Token));
            Assert.Equal(cts.Token, exception.CancellationToken);
        }
    }

    [Fact]
    public void Verify_ReportsProgressAndReturnsResult()
    {
        var reports = new List<OperationProgress>();
        using var context = new Context();

        var result = Reader.Verify(context, Fixture("C.jpg"), progress: new SyncProgress<OperationProgress>(reports.Add));

        Assert.True(result.HasManifest);
        Assert.Equal(
            [C2paProgressPhase.Reading, C2paProgressPhase.VerifyingManifest, C2paProgressPhase.VerifyingSignature, C2paProgressPhase.VerifyingAssetHash],
            reports.Select(report => report.Phase).Distinct());
    }

    [Fact]
    public void Verify_PreCanceledToken_ThrowsBeforeOpeningTheFile()
    {
        var reports = 0;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var context = new Context();

        var exception = Assert.Throws<OperationCanceledException>(() =>
            Reader.Verify(context, Fixture("C.jpg"), progress: new SyncProgress<OperationProgress>(_ => reports++), cancellationToken: cts.Token));
        var missing = Assert.Throws<OperationCanceledException>(() =>
            Reader.Verify(context, Fixture("does-not-exist.jpg"), cancellationToken: cts.Token));

        Assert.Equal(cts.Token, exception.CancellationToken);
        Assert.Equal(cts.Token, missing.CancellationToken);
        Assert.Equal(0, reports);
        Assert.True(Reader.Verify(context, Fixture("C.jpg")).HasManifest);
    }

    [Fact]
    public void Verify_CanceledMidOperation_ThrowsInsteadOfReturningAResult()
    {
        using var cts = new CancellationTokenSource();
        using var context = new Context();
        var progress = new SyncProgress<OperationProgress>(report =>
        {
            if (report.Phase == C2paProgressPhase.VerifyingSignature)
                cts.Cancel();
        });

        var exception = Assert.Throws<OperationCanceledException>(() =>
            Reader.Verify(context, Fixture("C.jpg"), progress: progress, cancellationToken: cts.Token));

        Assert.Equal(cts.Token, exception.CancellationToken);
        Assert.False(context.IsCancellationRequested);
        Assert.True(Reader.Verify(context, Fixture("C.jpg")).HasManifest);
    }

    [Fact]
    public void Verify_ContextCancel_ThrowsOperationCanceled()
    {
        using var context = new Context();

        var exception = Assert.Throws<OperationCanceledException>(() =>
            Reader.Verify(context, Fixture("C.jpg"), progress: new SyncProgress<OperationProgress>(_ => context.Cancel())));

        Assert.False(exception.CancellationToken.CanBeCanceled);
        Assert.True(context.IsCancellationRequested);
        Assert.Throws<OperationCanceledException>(() => Reader.Verify(context, Fixture("C.jpg")));
    }

    // Fetching the remote manifest is where verification can wait on the network, and it must not be reported as a remote error.
    [Fact]
    public void Verify_ResolverCanCancel_ThrowsInsteadOfReportingRemoteFailure()
    {
        using var cts = new CancellationTokenSource();
        var resolver = new StubResolver(token =>
        {
            cts.Cancel();
            token.ThrowIfCancellationRequested();
            return new HttpResolverResponse { Status = 500 };
        });
        using var context = BuildContext(resolver);

        var exception = Assert.Throws<OperationCanceledException>(() =>
            Reader.Verify(context, Fixture("cloud.jpg"), cancellationToken: cts.Token));

        Assert.Equal(cts.Token, exception.CancellationToken);
        Assert.Equal(cts.Token, resolver.Token);
    }

    private static Context BuildContext(IHttpResolver resolver)
    {
        using var builder = new ContextBuilder();
        builder.SetHttpResolver(resolver);
        return builder.Build();
    }

    private static byte[] SignWithRemoteManifest(Uri remoteUrl, out byte[] manifest)
    {
        using var context = new Context();
        using var builder = CreateBuilder(context);
        builder.SetNoEmbed();
        builder.SetRemoteUrl(remoteUrl);
        using var source = File.OpenRead(Fixture("no_manifest.jpg"));
        using var output = new MemoryStream();
        manifest = builder.Sign(source, output, "image/jpeg", CreateSignerInfo());
        return output.ToArray();
    }

    private static Context CreateArchiveContext()
    {
        using var builder = new ContextBuilder();
        builder.SetSettings("""{"builder":{"generate_c2pa_archive":true}}""");
        return builder.Build();
    }

    private static Builder CreateBuilderWithIngredient(Context context)
    {
        var builder = CreateBuilder(context);
        using var ingredient = File.OpenRead(Fixture("C.jpg"));
        builder.AddIngredient($$"""{"title":"Ingredient","relationship":"componentOf","label":"{{IngredientLabel}}"}""", "image/jpeg", ingredient);
        return builder;
    }

    private static Builder CreateBuilder(Context context)
    {
        var builder = new Builder(context).WithDefinition(new ManifestDefinition
        {
            Title = "Cancellation",
            Format = "image/jpeg",
            ClaimGeneratorInfo = [new ClaimGeneratorInfo { Name = "c2pa.net tests" }],
        });
        builder.SetIntent(C2paBuilderIntent.Create, C2paDigitalSourceType.DigitalCapture);
        return builder;
    }

    private static SignerInfo CreateSignerInfo()
    {
        return new SignerInfo(
            SigningAlg.Ps256,
            File.ReadAllText(Fixture(Path.Combine("certs", "rs256.pub"))),
            File.ReadAllText(Fixture(Path.Combine("certs", "rs256.pem"))));
    }

    private sealed class CancelingAsyncSigner(CancellationTokenSource cts) : IAsyncSigner
    {
        public CancellationToken Token { get; private set; }

        public SigningAlg Alg => SigningAlg.Ps256;

        public string Certs { get; } = File.ReadAllText(Fixture(Path.Combine("certs", "rs256.pub")));

        public Uri? TimeAuthorityUrl => null;

        public async Task<ReadOnlyMemory<byte>> SignAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            Token = cancellationToken;
            await cts.CancelAsync();
            await Task.Delay(Timeout, cancellationToken);
            throw new TimeoutException("The signer's cancellation token wasn't canceled.");
        }
    }

    private sealed class StubResolver(Func<CancellationToken, HttpResolverResponse> resolve) : IHttpResolver
    {
        public CancellationToken Token { get; private set; }

        public HttpResolverResponse Resolve(HttpResolverRequest request, CancellationToken cancellationToken)
        {
            Token = cancellationToken;
            return resolve(cancellationToken);
        }
    }
}