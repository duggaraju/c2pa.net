// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using System.Security.Cryptography;

namespace ContentAuthenticity.Tests;

public sealed class FileSigningTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("c2pa-file-signing-").FullName;
    private readonly string input;
    private readonly byte[] inputBytes;

    public FileSigningTests()
    {
        input = Path.Combine(directory, "input.jpg");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "no_manifest.jpg"), input);
        inputBytes = File.ReadAllBytes(input);
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);

    [Fact]
    public void Sign_NewOutput_WritesSignedFileAndLeavesInputUnchanged()
    {
        var output = Path.Combine(directory, "output.jpg");
        using var signer = new RsaCallbackSigner();
        using var context = new Context();
        using var builder = CreateBuilder(context);

        builder.Sign(input, output, signer: signer);

        using var reader = new Reader(context).WithFile(output);
        Assert.Equal("File signing test", reader.Store.Manifests[reader.Store.ActiveManifest!].Title);
        Assert.Equal(inputBytes, File.ReadAllBytes(input));
        AssertDirectoryContains("input.jpg", "output.jpg");
    }

    [Fact]
    public void Sign_ExistingOutput_IsReplacedOnlyWithOverwrite()
    {
        var output = Path.Combine(directory, "output.jpg");
        byte[] existing = [1, 2, 3];
        File.WriteAllBytes(output, existing);
        using var signer = new RsaCallbackSigner();
        using var context = new Context();
        using var builder = CreateBuilder(context);

        Assert.Throws<IOException>(() => builder.Sign(input, output, signer: signer));
        Assert.Equal(existing, File.ReadAllBytes(output));
        Assert.Equal(0, signer.CallCount);

        builder.Sign(input, output, signer: signer, overwrite: true);

        using var reader = new Reader(context).WithFile(output);
        Assert.NotNull(reader.Store.ActiveManifest);
        AssertDirectoryContains("input.jpg", "output.jpg");
    }

    [Fact]
    public void Sign_OutputAliasesInput_ThrowsWithoutModifyingInput()
    {
        var link = Path.Combine(directory, "link.jpg");
        List<string> aliases =
        [
            input,
            Path.GetRelativePath(Environment.CurrentDirectory, input),
            Path.Combine(directory, "missing", "..", "input.jpg"),
        ];
        if (TryCreateLink(() => File.CreateSymbolicLink(link, input)))
            aliases.Add(link);
        using var signer = new RsaCallbackSigner();
        using var context = new Context();
        using var builder = CreateBuilder(context);

        foreach (var alias in aliases)
            Assert.Throws<ArgumentException>("output", () => builder.Sign(input, alias, signer: signer, overwrite: true));

        Assert.Equal(0, signer.CallCount);
        Assert.Equal(inputBytes, File.ReadAllBytes(input));
    }

    [Fact]
    public void Sign_OutputAliasesInputThroughLinkedDirectory_ThrowsWithoutModifyingInput()
    {
        var linkedDirectory = Path.Combine(directory, "linked");
        if (!TryCreateLink(() => Directory.CreateSymbolicLink(linkedDirectory, directory)))
            return;
        using var signer = new RsaCallbackSigner();
        using var context = new Context();
        using var builder = CreateBuilder(context);

        Assert.Throws<IOException>(() => builder.Sign(input, Path.Combine(linkedDirectory, "input.jpg"), signer: signer, overwrite: true));

        Assert.Equal(0, signer.CallCount);
        Assert.Equal(inputBytes, File.ReadAllBytes(input));
        AssertDirectoryContains("input.jpg");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Sign_SignerFailure_LeavesDestinationUnchanged(bool outputExists)
    {
        var output = Path.Combine(directory, "output.jpg");
        byte[] existing = [1, 2, 3];
        if (outputExists)
            File.WriteAllBytes(output, existing);
        using var signer = new RsaCallbackSigner { Fail = true };
        using var context = new Context();
        using var builder = CreateBuilder(context);

        Assert.Throws<C2paException>(() => builder.Sign(input, output, signer: signer, overwrite: true));

        Assert.Equal(1, signer.CallCount);
        Assert.Equal(outputExists, File.Exists(output));
        if (outputExists)
            Assert.Equal(existing, File.ReadAllBytes(output));
        Assert.Equal(inputBytes, File.ReadAllBytes(input));
        AssertDirectoryContains(outputExists ? ["input.jpg", "output.jpg"] : ["input.jpg"]);
    }

    [Fact]
    public void Sign_OutputCreatedWhileSigning_FailsFinalMoveAndKeepsThatFile()
    {
        var output = Path.Combine(directory, "output.jpg");
        byte[] concurrent = [4, 5, 6];
        using var signer = new RsaCallbackSigner { OnSign = () => File.WriteAllBytes(output, concurrent) };
        using var context = new Context();
        using var builder = CreateBuilder(context);

        Assert.Throws<IOException>(() => builder.Sign(input, output, signer: signer));

        Assert.Equal(1, signer.CallCount);
        Assert.Equal(concurrent, File.ReadAllBytes(output));
        AssertDirectoryContains("input.jpg", "output.jpg");
    }

    [Fact]
    public void ToArchive_ExistingLongerFile_IsReplacedOnlyWithOverwrite()
    {
        var archive = Path.Combine(directory, "builder.c2pa");
        var existing = new byte[1024 * 1024];
        File.WriteAllBytes(archive, existing);
        using var context = new Context();
        using var builder = CreateBuilder(context);

        Assert.Throws<IOException>(() => builder.ToArchive(archive));
        Assert.Equal(existing, File.ReadAllBytes(archive));

        builder.ToArchive(archive, overwrite: true);

        Assert.True(new FileInfo(archive).Length < existing.Length);
        using var restored = new Builder(context).WithArchive(archive);
        AssertDirectoryContains("builder.c2pa", "input.jpg");
    }

    private static Builder CreateBuilder(Context context)
    {
        var builder = new Builder(context).WithDefinition(new ManifestDefinition
        {
            Title = "File signing test",
            Format = "image/jpeg",
            ClaimGeneratorInfo = [new ClaimGeneratorInfo { Name = "c2pa.net tests" }],
        });
        builder.SetIntent(C2paBuilderIntent.Create, C2paDigitalSourceType.DigitalCapture);
        return builder;
    }

    private void AssertDirectoryContains(params string[] names) =>
        Assert.Equal(names.Order(StringComparer.Ordinal), Directory.GetFiles(directory).Select(Path.GetFileName).Order(StringComparer.Ordinal));

    // Creating symbolic links on Windows requires elevation or Developer Mode.
    private static bool TryCreateLink(Action create)
    {
        try
        {
            create();
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    private sealed class RsaCallbackSigner : ICallbackSigner, IDisposable
    {
        private readonly RSA key = RSA.Create();

        public RsaCallbackSigner()
        {
            key.ImportFromPem(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "certs", "rs256.pem")));
            Certs = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "certs", "rs256.pub"));
        }

        public bool Fail { get; init; }

        public Action? OnSign { get; init; }

        public int CallCount { get; private set; }

        public SigningAlg Alg => SigningAlg.Ps256;

        public string Certs { get; }

        public Uri? TimeAuthorityUrl => null;

        public int Sign(ReadOnlySpan<byte> data, Span<byte> hash)
        {
            CallCount++;
            OnSign?.Invoke();
            if (Fail)
                return -1;
            var signature = key.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
            signature.CopyTo(hash);
            return signature.Length;
        }

        public void Dispose() => key.Dispose();
    }
}