// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Represents an invalid or expired Spaces token.</summary>
public sealed class SpaceTokenException : SpaceException
{
    /// <summary>Initializes a new instance of the <see cref="SpaceTokenException"/> class.</summary>
    public SpaceTokenException() { }

    /// <summary>Initializes a new instance of the <see cref="SpaceTokenException"/> class with an error message.</summary>
    /// <param name="message">The message describing the failure.</param>
    public SpaceTokenException(string message) : base(message) { }

    /// <summary>Initializes a new instance of the <see cref="SpaceTokenException"/> class with an error message and cause.</summary>
    /// <param name="message">The message describing the failure.</param>
    /// <param name="inner">The exception that caused the failure.</param>
    public SpaceTokenException(string message, Exception inner) : base(message, inner) { }

    /// <summary>Initializes a token failure with its protocol code.</summary>
    internal SpaceTokenException(string message, string code) : base(message) => Code = code;

    /// <summary>Initializes a token failure with its protocol code and original cause.</summary>
    internal SpaceTokenException(string message, string code, Exception inner) : base(message, inner) => Code = code;

    /// <inheritdoc/>
    public override string Code { get; } = "BadJwt";
}
