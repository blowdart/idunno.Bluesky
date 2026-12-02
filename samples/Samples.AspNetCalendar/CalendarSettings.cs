// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto;

namespace Samples.AspNetCalendar;

/// <summary>Identifies the one calendar and managing application served by this sample.</summary>
public sealed class CalendarSettings
{
    /// <summary>Initializes a new instance of the <see cref="CalendarSettings"/> class.</summary>
    /// <param name="owner">The calendar authority and immutable application owner.</param>
    /// <param name="origin">The application's public HTTPS origin.</param>
    /// <param name="grantsPath">The absolute path of the private, durable grants file.</param>
    /// <exception cref="ArgumentException">An origin or storage path is unsuitable for the sample.</exception>
    public CalendarSettings(Did owner, Uri origin, string grantsPath)
    {
        if (!origin.IsAbsoluteUri || origin.Scheme != Uri.UriSchemeHttps ||
            origin.IsLoopback || !origin.IsDefaultPort || origin.HostNameType != UriHostNameType.Dns ||
            origin.AbsolutePath != "/" || origin.UserInfo.Length != 0 ||
            origin.Query.Length != 0 || origin.Fragment.Length != 0)
        {
            throw new ArgumentException("Use a public HTTPS DNS origin without a port, path, query or fragment.", nameof(origin));
        }

        if (!Path.IsPathFullyQualified(grantsPath))
        {
            throw new ArgumentException("Use an absolute grants path outside the source tree and web root.", nameof(grantsPath));
        }

        Owner = owner;
        Origin = origin;
        GrantsPath = Path.GetFullPath(grantsPath);
        Space = new SpaceAtUri(owner, new Nsid("community.lexicon.calendar.collection"), "team");
        ManagingApp = new AtProtoServiceReference(new Did($"did:web:{origin.IdnHost}"), "calendar-manager");
    }

    /// <summary>Gets the calendar authority.</summary>
    public Did Owner { get; }

    /// <summary>Gets the public application origin.</summary>
    public Uri Origin { get; }

    /// <summary>Gets the private grants file path.</summary>
    public string GrantsPath { get; }

    /// <summary>Gets the shared calendar Space reference.</summary>
    public SpaceAtUri Space { get; }

    /// <summary>Gets the managing application's DID service reference.</summary>
    public AtProtoServiceReference ManagingApp { get; }

    /// <summary>Gets the public OAuth client metadata URL.</summary>
    public Uri ClientId => new(Origin, "oauth-client-metadata.json");

    /// <summary>Loads the required deployment settings without supplying an implicit owner.</summary>
    /// <param name="configuration">The application configuration.</param>
    /// <returns>The validated deployment settings.</returns>
    /// <exception cref="InvalidOperationException">A required setting is missing.</exception>
    public static CalendarSettings Load(IConfiguration configuration)
    {
        string owner = configuration["Calendar:OwnerDid"] ??
            throw new InvalidOperationException("Set Calendar:OwnerDid to the authority account's DID.");
        string origin = configuration["Calendar:PublicOrigin"] ??
            throw new InvalidOperationException("Set Calendar:PublicOrigin to the public HTTPS origin.");
        string path = configuration["Calendar:GrantsPath"] ??
            throw new InvalidOperationException("Set Calendar:GrantsPath to a private absolute file path.");

        return new CalendarSettings(new Did(owner), new Uri(origin, UriKind.Absolute), path);
    }
}
