// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

using Blake3.Managed;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Maintains the additive set hash used by Spaces repository commits.</summary>
/// <remarks>
/// <para>The state is a multiset hash: adding the same element twice requires removing it twice. Instances are mutable
/// and are not thread-safe. A matching digest does not authenticate a commit.</para>
/// </remarks>
public sealed class SpaceLtHash : IEquatable<SpaceLtHash>
{
    /// <summary>The length, in bytes, of a persisted hash state.</summary>
    public const int StateLength = 2048;

    private readonly byte[] _state;

    /// <summary>Initializes a new instance of the <see cref="SpaceLtHash"/> class with an empty state.</summary>
    public SpaceLtHash() => _state = new byte[StateLength];

    /// <summary>Initializes a new instance of the <see cref="SpaceLtHash"/> class from a persisted state.</summary>
    /// <param name="state">The previously persisted hash state.</param>
    /// <exception cref="ArgumentException">The state is not exactly <see cref="StateLength"/> bytes.</exception>
    public SpaceLtHash(ReadOnlySpan<byte> state)
    {
        if (state.Length != StateLength)
        {
            throw new ArgumentException($"The LtHash state must contain exactly {StateLength} bytes.", nameof(state));
        }

        _state = state.ToArray();
    }

    /// <summary>Gets a value that indicates whether every lane of the state is zero.</summary>
    /// <value><see langword="true"/> if the state is zero; otherwise, <see langword="false"/>.</value>
    public bool IsEmpty => _state.AsSpan().IndexOfAnyExcept((byte)0) < 0;

    /// <summary>Adds an element to the multiset hash.</summary>
    /// <param name="element">The element to add.</param>
    /// <returns>The current hash.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="element"/> is <see langword="null"/>.</exception>
    public SpaceLtHash Add(string element)
    {
        Update(element, remove: false);
        return this;
    }

    /// <summary>Removes an element from the multiset hash.</summary>
    /// <param name="element">The element to remove.</param>
    /// <returns>The current hash.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="element"/> is <see langword="null"/>.</exception>
    public SpaceLtHash Remove(string element)
    {
        Update(element, remove: true);
        return this;
    }

    /// <summary>Returns a copy of the complete state for persistence.</summary>
    /// <returns>A copy of the hash state.</returns>
    public byte[] GetState() => (byte[])_state.Clone();

    /// <summary>Computes the SHA-256 digest of the complete state.</summary>
    /// <returns>The repository commit digest.</returns>
    public byte[] GetDigest() => SHA256.HashData(_state);

    /// <summary>Determines whether another hash has the same state.</summary>
    /// <param name="other">The hash to compare.</param>
    /// <returns><see langword="true"/> if the states match; otherwise, <see langword="false"/>.</returns>
    public bool Equals(SpaceLtHash? other) => other is not null && _state.AsSpan().SequenceEqual(other._state);

    /// <summary>Determines whether an object is a hash with the same state.</summary>
    /// <param name="obj">The object to compare.</param>
    /// <returns><see langword="true"/> if the states match; otherwise, <see langword="false"/>.</returns>
    public override bool Equals(object? obj) => obj is SpaceLtHash other && Equals(other);

    /// <summary>Calculates a hash code for the current state.</summary>
    /// <returns>A hash code for the current state.</returns>
    public override int GetHashCode()
    {
        HashCode hash = new();
        foreach (byte value in _state)
        {
            hash.Add(value);
        }

        return hash.ToHashCode();
    }

    /// <summary>Clears a temporary state used while reading a snapshot.</summary>
    internal void Clear() => CryptographicOperations.ZeroMemory(_state);

    /// <summary>Updates each little-endian lane with the BLAKE3 expansion of an element.</summary>
    private void Update(string element, bool remove)
    {
        ArgumentNullException.ThrowIfNull(element);
        byte[] bytes = Encoding.UTF8.GetBytes(element);
        byte[] expanded = new byte[StateLength];
        try
        {
            using Hasher hasher = Hasher.New();
            hasher.Update(bytes);
            hasher.Finalize(expanded);
            for (int offset = 0; offset < StateLength; offset += sizeof(ushort))
            {
                ushort current = BinaryPrimitives.ReadUInt16LittleEndian(_state.AsSpan(offset));
                ushort operand = BinaryPrimitives.ReadUInt16LittleEndian(expanded.AsSpan(offset));
                ushort updated = remove ? unchecked((ushort)(current - operand)) : unchecked((ushort)(current + operand));
                BinaryPrimitives.WriteUInt16LittleEndian(_state.AsSpan(offset), updated);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            CryptographicOperations.ZeroMemory(expanded);
        }
    }
}
