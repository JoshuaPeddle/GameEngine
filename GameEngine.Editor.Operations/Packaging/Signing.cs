using System.ComponentModel;

namespace GameEngine.Editor.Operations.Packaging;

// Keys and passwords are only ever named, and only with names the user declared when starting the
// server. The values go from this process's environment to the tool that signs and nowhere else.
public sealed record AndroidSigning
{
    [Description("Name of the environment variable that holds the path of the keystore file. The user declares these names with --signing-variable when starting the server.")]
    public required string KeystoreVariable { get; init; }

    [Description("Name of the environment variable that holds the keystore password.")]
    public required string KeystorePasswordVariable { get; init; }

    [Description("Alias of the key in the keystore. An alias is not a secret.")]
    public required string KeyAlias { get; init; }

    [Description("Name of the environment variable that holds the key password. Defaults to the keystore password.")]
    public string? KeyPasswordVariable { get; init; }
}

public sealed record IosSigning
{
    [Description("Name of the signing certificate in the login keychain, like 'Apple Distribution: Studio (TEAMID)'.")]
    public required string Certificate { get; init; }

    [Description("Name of the installed provisioning profile.")]
    public required string Profile { get; init; }
}
