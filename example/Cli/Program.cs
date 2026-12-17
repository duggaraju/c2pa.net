// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using ContentAuthenticity;
using System.CommandLine;
using System.Text.Json;

namespace Cli;

class Program
{
    private static readonly object ProgressLock = new();
    private static readonly IProgress<OperationProgress> ConsoleProgress = new ConsoleProgressReporter();

    static async Task<int> Main(string[] args)
    {
        var rootCommand = new RootCommand("C2PA .NET CLI - Content Provenance and Authenticity tool");

        // Remote manifest URLs come from the files being read, so send requests with a client that refuses
        // internal addresses. HttpResolver uses the client as configured and doesn't dispose it.
        using var httpClient = GuardedHttpClient.Create();
        using var contextBuilder = new ContextBuilder();
        contextBuilder.SetHttpResolver(new HttpResolver(httpClient));

        // Global option: path to a settings file (.json or .toml) applied to
        // the shared context builder before any subcommand runs.
        var settingsOption = new Option<FileInfo?>("--settings", "-s")
        {
            Description = "Path to a settings file (.json or .toml) to apply to the context",
            Recursive = true
        };
        settingsOption.Validators.Add(result =>
        {
            var file = result.GetValue(settingsOption);
            if (file != null && !file.Exists)
            {
                result.AddError($"Settings file does not exist: {file.FullName}");
            }
        });
        rootCommand.Options.Add(settingsOption);

        // Add version command
        var versionCommand = new Command("version", "Display the C2PA SDK version");
        versionCommand.SetAction((_) =>
        {
            Console.WriteLine("C2PA .NET CLI");
            Console.WriteLine($"C2PA SDK Version: {C2pa.Version}");
            Console.WriteLine($"Supported MimeTypes: {string.Join(", ", C2pa.SupportedMimeTypes)}");
            Console.WriteLine($"Reader supported MimeTypes: {string.Join(", ", Reader.SupportedMimeTypes)}");
            Console.WriteLine($"Builder supported MimeTypes: {string.Join(", ", Builder.SupportedMimeTypes)}");
        });
        rootCommand.Subcommands.Add(versionCommand);

        // Add read command
        var readCommand = CreateReadCommand(contextBuilder);
        rootCommand.Subcommands.Add(readCommand);

        // Add sign command
        var signCommand = CreateSignCommand(contextBuilder);
        rootCommand.Subcommands.Add(signCommand);

        try
        {
            var result = rootCommand.Parse(args);

            // Apply the optional global settings file before invoking the
            // selected subcommand so all commands see the same configuration.
            var settingsFile = result.GetValue(settingsOption);
            if (settingsFile is not null)
            {
                var contents = File.ReadAllText(settingsFile.FullName);
                var format = settingsFile.Extension.TrimStart('.').ToLowerInvariant();
                if (string.IsNullOrEmpty(format))
                {
                    format = "json";
                }
                contextBuilder.SetSettings(contents, format);
            }

            return await result.InvokeAsync();
        }
        catch (C2paException ex)
        {
            Console.Error.WriteLine($"C2PA Error: {ex.Message}");
            return 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static Command CreateReadCommand(ContextBuilder contextBuilder)
    {
        var readCommand = new Command("read", "Read and display C2PA manifest data from a file");

        var inputOption = new Option<FileInfo>(
            "-i", "--input"
            )
        {
            Description = "Input file path to read C2PA data from",
            Required = true
        };
        inputOption.Validators.Add(result =>
        {
            var file = result.GetValue(inputOption);
            if (file != null && !file.Exists)
            {
                result.AddError($"Input file does not exist: {file.FullName}");
            }
        });

        var prettyOption = new Option<bool>(
            "--pretty", "-p"
            )
        {
            Description = "Pretty print JSON output"
        };

        var detailedOption = new Option<bool>(
            "--detailed", "-d"
            )
        {
            Description = "Print detailed JSON output"
        };

        var crJsonOption = new Option<bool>(
            "--crjson", "-c"
            )
        {
            Description = "Print CRJSON output"
        };

        readCommand.Options.Add(inputOption);
        readCommand.Options.Add(prettyOption);
        readCommand.Options.Add(detailedOption);
        readCommand.Options.Add(crJsonOption);
        readCommand.Validators.Add(result =>
        {
            var useDetailed = result.GetValue(detailedOption);
            var useCrJson = result.GetValue(crJsonOption);
            if (useDetailed && useCrJson)
            {
                result.AddError("Options --detailed/-d and --crjson/-c are mutually exclusive.");
            }
        });
        readCommand.SetAction((result, cancellationToken) => RunCancelable(() =>
        {
            var input = result.GetRequiredValue(inputOption);
            var pretty = result.GetRequiredValue(prettyOption);
            var useDetailed = result.GetRequiredValue(detailedOption);
            var useCrJson = result.GetRequiredValue(crJsonOption);
            Console.WriteLine($"Reading C2PA data from: {input.FullName}");
            using var context = contextBuilder.Build();
            using var reader = new Reader(context).WithFile(input.FullName, progress: ConsoleProgress, cancellationToken: cancellationToken);
            var json = useDetailed ? reader.DetailedJson : useCrJson ? reader.CrJson : reader.Json;
            FinishProgressLine();

            if (pretty)
            {
                // Parse and re-format JSON for pretty printing
                using var document = JsonDocument.Parse(json);
                var options = new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
                };
                json = JsonSerializer.Serialize(document.RootElement, options);
            }

            Console.WriteLine("C2PA Manifest Data:");
            Console.WriteLine(json);

            Console.WriteLine("Manifest Store:");
            Console.WriteLine(reader.Store.ToJson());
        }));

        return readCommand;
    }

    private static Command CreateSignCommand(ContextBuilder contextBuilder)
    {
        var signCommand = new Command("sign", "Sign a file with C2PA manifest");

        var inputOption = new Option<FileInfo>(
            "--input", "-i"
            )
        {
            Description = "Input file to sign",
            Required = true
        };

        inputOption.Validators.Add(result =>
        {
            var file = result.GetValue(inputOption);
            if (file != null && !file.Exists)
            {
                result.AddError($"Input file does not exist: {file.FullName}");
            }
        });

        var outputOption = new Option<FileInfo>(
            "--output", "-o")
        {
            Description = "Output file path for signed file",
            Required = true
        };

        var forceOption = new Option<bool>(
            "--force", "-f")
        {
            Description = "Overwrite the output file if it already exists"
        };

        var manifestOption = new Option<FileInfo>(
            "--manifest", "-m"
            )
        {
            Description = "Manifest definition JSON file",
            Required = true
        };
        manifestOption.Validators.Add(result =>
        {
            var file = result.GetValue(manifestOption);
            if (file != null && !file.Exists)
            {
                result.AddError($"Manifest file does not exist: {file.FullName}");
            }
        });

        var certOption = new Option<FileInfo>(
            "-c", "--certificate"
            )
        {
            Description = "Certificate file path (.pem or .crt)",
            Required = true
        };
        certOption.Validators.Add(result =>
        {
            var file = result.GetValue(certOption);
            if (file != null && !file.Exists)
            {
                result.AddError($"Certificate file does not exist: {file.FullName}");
            }
        });

        var keyOption = new Option<FileInfo>(
            "-k", "--private-key"
            )
        {
            Description = "Private key file path (.pem or .key)"
        };
        keyOption.Validators.Add(result =>
        {
            var file = result.GetValue(keyOption);
            if (file != null && !file.Exists)
            {
                result.AddError($"Private key file does not exist: {file.FullName}");
            }
        });

        var tsaUrlOption = new Option<Uri?>(
            "--tsa-url"
            )
        {
            Description = "Time Authority URL for timestamping",
            CustomParser = result =>
            {
                var value = result.Tokens.Count > 0 ? result.Tokens[0].Value : null;
                if (string.IsNullOrEmpty(value))
                {
                    return null;
                }
                if (Uri.TryCreate(value, UriKind.Absolute, out var uri))
                {
                    return uri;
                }
                result.AddError($"Invalid URI: {value}");
                return null;
            }
        };

        signCommand.Add(inputOption);
        signCommand.Add(outputOption);
        signCommand.Add(forceOption);
        signCommand.Add(manifestOption);
        signCommand.Add(certOption);
        signCommand.Add(keyOption);
        signCommand.Add(tsaUrlOption);

        signCommand.SetAction((result, cancellationToken) => RunCancelable(() =>
        {
            var input = result.GetRequiredValue(inputOption);
            var output = result.GetRequiredValue(outputOption);
            var force = result.GetValue(forceOption);
            var manifestFile = result.GetRequiredValue(manifestOption);
            var keyFile = result.GetRequiredValue(keyOption);
            var certFile = result.GetRequiredValue(certOption);
            var tsaUrl = result.GetValue(tsaUrlOption);
            Console.WriteLine($"Signing file: {input.FullName}");

            // Create or load manifest definition
            var manifest = File.ReadAllText(manifestFile.FullName);

            Console.WriteLine("Using file-based signer with provided certificate and key");
            var certContent = File.ReadAllText(certFile.FullName);
            var keyContent = File.ReadAllText(keyFile.FullName);
            // using var signer = new Signer(new SignerInfo(alg, certContent, keyContent, tsaUrl));
            using var signer = new FileSigner(certContent, keyContent, tsaUrl);
            var alg = signer.Alg;
            Console.WriteLine($"Detected signing algorithm: {alg}");

            // Create builder and sign
            contextBuilder.SetSigner(signer);
            using var context = contextBuilder.Build();
            using var builder = new Builder(context).WithDefinition(manifest);
            builder.Sign(input.FullName, output.FullName, overwrite: force, progress: ConsoleProgress, cancellationToken: cancellationToken);
            FinishProgressLine();

            Console.WriteLine($"Successfully signed file: {output.FullName}");
        }));

        return signCommand;
    }

    // Ctrl+C or SIGTERM cancels the running read or sign operation.
    private static Task<int> RunCancelable(Action action)
    {
        try
        {
            action();
            return Task.FromResult(0);
        }
        catch (OperationCanceledException)
        {
            FinishProgressLine();
            Console.Error.WriteLine("Canceled.");
            return Task.FromResult(130);
        }
    }

    // Progress<T> would post reports to the thread pool, so they could print after the operation finished.
    private sealed class ConsoleProgressReporter : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value)
        {
            var progress = value.Fraction is { } fraction
                ? $"{value.Current}/{value.Total} ({fraction:P0})"
                : $"step {value.Current}";

            lock (ProgressLock)
            {
                Console.Write($"\rProgress: {value.Phase} - {progress}   ");
            }
        }
    }

    private static void FinishProgressLine()
    {
        lock (ProgressLock)
        {
            Console.WriteLine();
        }
    }

}