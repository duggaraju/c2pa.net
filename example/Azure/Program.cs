// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using Azure.Identity;
using ContentAuthenticity;
using ContentAuthenticity.Bindings;

namespace C2paSample;

partial class Program
{
    public static void Main(string[] args)
    {
        Console.WriteLine("Version: {0}", C2pa.Version);
        Console.WriteLine("Supported Extensions: {0}", string.Join(",", C2pa.SupportedMimeTypes));

        if (args.Length is < 1 or > 2)
            throw new ArgumentException("Usage: Azure <input-file> [<output-file>]", nameof(args));

        string inputFile = args[0];
        string? outputFile = args.Length > 1 ? args[1] : null;

        if (string.IsNullOrEmpty(inputFile))
            throw new ArgumentNullException(nameof(inputFile), "No filename was provided.");
        if (!File.Exists(inputFile))
            throw new IOException($"No file exists with the filename of {inputFile}.");

        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "settings.json"));
        using var contextBuilder = new ContextBuilder();
        contextBuilder.SetHttpResolver(new HttpResolver());
        contextBuilder.SetSettings(json);

        if (outputFile != null)
        {
            var credential = new DefaultAzureCredential(true);
            var config = new TrustedSignerConfiguration
            {
                EndpointUri = "https://eus.codesigning.azure.net/",
                AccountName = "rai-provenance-sign",
                CertificateProfile = "rai-poc-provenance-sign",
                Algorithm = SigningAlg.Ps384,
                TimeAuthorityUrl = new("http://timestamp.digicert.com"),
            };
            TrustedSigner signer = new(credential, config);
            contextBuilder.SetSigner(signer);
        }

        using var context = contextBuilder.Build();
        if (outputFile == null)
            ValidateFile(context, inputFile);
        else
            SignFile(context, inputFile, outputFile);
    }

    private static void ValidateFile(Context context, string inputFile)
    {
        using var reader = new Reader(context).WithFile(inputFile);
        if (reader != null)
        {
            Console.WriteLine(reader.Store.ToJson());
        }
        else
        {
            Console.WriteLine("No manifest found in file.");
        }
    }

    private static void SignFile(Context context, string inputFile, string outputFile)
    {

        ManifestDefinition manifest = new()
        {
            Format = Utils.GetMimeType(inputFile),
            ClaimGeneratorInfo =
            [
                new ClaimGeneratorInfo
                {
                   Name = "C# Binding test",
                   Version = "1.0.0"
                }
            ],
            Title = "C# Test Image",
            Assertions =
            [
                new CreativeWorkAssertion(
                    new CreativeWorkAssertionData("http://schema.org/", "CreativeWork")
                    {
                        Value = new Dictionary<string, object>
                        {
                            { "person", "Isaiah Carrington" }
                        }
                    })
            ]
        };

        using var builder = new Builder(context).WithDefinition(manifest);
        builder.Sign(inputFile, outputFile, overwrite: true);

        ValidateFile(context, outputFile);
    }
}