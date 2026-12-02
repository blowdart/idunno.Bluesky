// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Represents a failure while processing the Spaces protocol.</summary>
public abstract class SpaceException : AtProtoException
{
    /// <summary>Initializes a new instance of the <see cref="SpaceException"/> class.</summary>
    protected SpaceException() { }

    /// <summary>Initializes a new instance of the <see cref="SpaceException"/> class with an error message.</summary>
    /// <param name="message">The message describing the failure.</param>
    protected SpaceException(string message) : base(message) { }

    /// <summary>Initializes a new instance of the <see cref="SpaceException"/> class with an error message and cause.</summary>
    /// <param name="message">The message describing the failure.</param>
    /// <param name="inner">The exception that caused the failure.</param>
    protected SpaceException(string message, Exception inner) : base(message, inner) { }

    /// <summary>Gets the stable Spaces protocol failure code.</summary>
    public abstract string Code { get; }
}
