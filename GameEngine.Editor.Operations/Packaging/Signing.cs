using System.ComponentModel;

namespace GameEngine.Editor.Operations.Packaging;

// Keys and passwords are only ever named. The values go from this process's environment to
// the one build that needs them and appear in no argument, answer or log.
public sealed record AndroidSigning
{
    [Description("Name of the environment variable that holds the path of the keystore file.")]
    public required string KeystoreVariable { get; init; }

    [Description("Name of the environment variable that holds the keystore password.")]
    public required string KeystorePasswordVariable { get; init; }

    [Description("Alias of the key in the keystore. An alias is not a secret.")]
    public required string KeyAlias { get; init; }

    [Description("Name of the environment variable that holds the key password. Defaults to the keystore password.")]
    public string? KeyPasswordVariable { get; init; }

    public IReadOnlyDictionary<string, string> Resolve(List<string> arguments)
    {
        var keystore = Value(KeystoreVariable);
        if (!File.Exists(keystore))
            throw new OperationException($"The file named by {KeystoreVariable} does not exist.");

        var keyPassword = KeyPasswordVariable ?? KeystorePasswordVariable;
        var secrets = new Dictionary<string, string>
        {
            [KeystorePasswordVariable] = Value(KeystorePasswordVariable),
            [keyPassword] = Value(keyPassword)
        };

        arguments.AddRange(
        [
            "-p:AndroidKeyStore=true", $"-p:AndroidSigningKeyStore={keystore}", $"-p:AndroidSigningKeyAlias={KeyAlias}",
            $"-p:AndroidSigningStorePass=env:{KeystorePasswordVariable}", $"-p:AndroidSigningKeyPass=env:{keyPassword}"
        ]);
        return secrets;
    }

    private static string Value(string variable) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } value
            ? value
            : throw new OperationException(
                $"The environment variable {variable} is not set for this server. Set it where the client starts the server; never pass the value itself.");
}

public sealed record IosSigning
{
    [Description("Name of the signing certificate in the login keychain, like 'Apple Distribution: Studio (TEAMID)'.")]
    public required string Certificate { get; init; }

    [Description("Name of the installed provisioning profile.")]
    public required string Profile { get; init; }
}
