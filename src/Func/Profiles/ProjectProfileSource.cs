// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Configuration;
using Azure.Functions.Cli.IO;

namespace Azure.Functions.Cli.Profiles;

/// <summary>
/// Loads project-level profiles from <c>.func/profiles.json</c>.
/// </summary>
internal sealed class ProjectProfileSource(ProfileDocumentParser parser) : IProfileSource
{
    public const string ProfilesFileName = "profiles.json";

    private readonly ProfileDocumentParser _parser = parser ?? throw new ArgumentNullException(nameof(parser));

    public async Task<ProfileSourceSnapshot> LoadAsync(ProfileSourceContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        IFile file = context.WorkingDirectory.GetFile(Path.Combine(CliConfigurationNames.ProjectConfigFolderName, ProfilesFileName));
        ProfileSourceInfo source = new(ProfileSourceKind.Project, ".func/profiles.json", file.FullName);
        string? json = await file.ReadAllTextIfExistsAsync(cancellationToken);

        return json is null
            ? ProfileSourceSnapshot.Empty(source)
            : _parser.ParseCustomProfiles(json, source);
    }
}
