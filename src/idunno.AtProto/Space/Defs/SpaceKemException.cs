// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Represents an invalid Spaces key encapsulation key.</summary>
public sealed class SpaceKemException : SpaceException
{
    /// <summary>Initializes a new instance of the <see cref="SpaceKemException"/> class.</summary>
    public SpaceKemException() { }

    /// <summary>Initializes a new instance of the <see cref="SpaceKemException"/> class with an error message.</summary>
    /// <param name="message">The message describing the failure.</param>
    public SpaceKemException(string message) : base(message) { }

    /// <summary>Initializes a new instance of the <see cref="SpaceKemException"/> class with an error message and cause.</summary>
    /// <param name="message">The message describing the failure.</param>
    /// <param name="inner">The exception that caused the failure.</param>
    public SpaceKemException(string message, Exception inner) : base(message, inner) { }

    /// <inheritdoc/>
    public override string Code => "InvalidKemKey";
}
