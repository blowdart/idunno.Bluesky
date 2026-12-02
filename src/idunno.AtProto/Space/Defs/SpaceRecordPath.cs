// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Parses and formats collection and record-key paths in Spaces repositories.</summary>
public static class SpaceRecordPath
{
    /// <summary>Parses a repository record path.</summary>
    /// <param name="path">The collection and record key separated by a slash.</param>
    /// <returns>The collection and record key.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="SpaceRepoVerificationException">The path has an invalid collection or record key.</exception>
    public static (Nsid Collection, RecordKey Rkey) Parse(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        string[] components = path.Split('/');
        if (components.Length != 2)
        {
            throw new SpaceRepoVerificationException("A STAR record path must contain exactly a collection and record key.");
        }

        try
        {
            return (new Nsid(components[0]), new RecordKey(components[1]));
        }
        catch (Exception exception) when (exception is ArgumentException or NsidFormatException or RecordKeyFormatException)
        {
            throw new SpaceRepoVerificationException("A STAR record path contains an invalid collection or record key.", exception);
        }
    }

    /// <summary>Formats a repository record path.</summary>
    /// <param name="collection">The record collection.</param>
    /// <param name="rkey">The record key.</param>
    /// <returns>The collection and record key separated by a slash.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    public static string Format(Nsid collection, RecordKey rkey)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(rkey);
        return $"{collection}/{rkey}";
    }
}
