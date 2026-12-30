using System.ComponentModel;

namespace GameEngine.Editor.Operations.Packaging;

public sealed record IosSigning
{
    [Description("Name of the signing certificate in the login keychain, like 'Apple Distribution: Studio (TEAMID)'.")]
    public required string Certificate { get; init; }

    [Description("Name of the installed provisioning profile.")]
    public required string Profile { get; init; }
}
