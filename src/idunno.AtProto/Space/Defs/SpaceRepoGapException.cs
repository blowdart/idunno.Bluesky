// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Represents a gap or divergence between a local repository and its synchronization history.</summary>
public sealed class SpaceRepoGapException : SpaceException
{
    /// <summary>Initializes a new instance of the <see cref="SpaceRepoGapException"/> class.</summary>
    public SpaceRepoGapException() { }

    /// <summary>Initializes a new instance of the <see cref="SpaceRepoGapException"/> class with an error message.</summary>
    /// <param name="message">The message describing the gap.</param>
    public SpaceRepoGapException(string message) : base(message) { }

    /// <summary>Initializes a new instance of the <see cref="SpaceRepoGapException"/> class with an error message and cause.</summary>
    /// <param name="message">The message describing the gap.</param>
    /// <param name="inner">The exception that caused the gap.</param>
    public SpaceRepoGapException(string message, Exception inner) : base(message, inner) { }

    /// <inheritdoc/>
    public override string Code => "RepoGap";
}
