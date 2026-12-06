// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
#if !NET9_0_OR_GREATER
using System.Text.Json.Nodes;
#endif

namespace idunno.AtProto.Moderation;

/// <summary>
/// Preserves a moderation report subject whose <c>$type</c> is not recognized by this SDK.
/// </summary>
/// <remarks>
/// <para>The report subject is an open Lexicon union, so a service can return a subject kind added after this SDK version
/// was built. Rather than failing the whole response, <see cref="SubjectTypeConverter"/> returns the subject as an
/// <see cref="UnknownSubject"/> holding its original JSON, and writes that JSON back unchanged when serialized.</para>
/// <para>Instances are only created by the SDK when reading JSON. Equality compares <see cref="TypeDiscriminator"/> and the
/// JSON content of <see cref="Value"/>, not the identity of the underlying JSON document.</para>
/// </remarks>
public sealed record UnknownSubject : SubjectType
{
    /// <summary>
    /// Initializes a new instance of the <see cref="UnknownSubject"/> record.
    /// </summary>
    /// <param name="value">The complete original JSON object for the subject, including its <c>$type</c>.</param>
    /// <param name="typeDiscriminator">The original Lexicon <c>$type</c> discriminator.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="typeDiscriminator"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> is not a JSON object.</exception>
    internal UnknownSubject(JsonElement value, string typeDiscriminator)
    {
        ArgumentNullException.ThrowIfNull(typeDiscriminator);

        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("An unknown subject must be a JSON object.", nameof(value));
        }

        Value = value;
        TypeDiscriminator = typeDiscriminator;
    }

    /// <summary>
    /// Gets the complete original JSON object for the subject, including its <c>$type</c>.
    /// </summary>
    public JsonElement Value { get; }

    /// <summary>
    /// Gets the original Lexicon <c>$type</c> discriminator of the subject.
    /// </summary>
    public string TypeDiscriminator { get; }

    /// <summary>
    /// Determines whether the specified <see cref="UnknownSubject"/> is equal to the current instance.
    /// </summary>
    /// <param name="other">The <see cref="UnknownSubject"/> to compare against the current instance.</param>
    /// <returns><see langword="true" /> if <paramref name="other"/> has the same discriminator and JSON content, otherwise <see langword="false" />.</returns>
    public bool Equals(UnknownSubject? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null || !string.Equals(TypeDiscriminator, other.TypeDiscriminator, StringComparison.Ordinal))
        {
            return false;
        }

#if NET9_0_OR_GREATER
        return JsonElement.DeepEquals(Value, other.Value);
#else
        return JsonNode.DeepEquals(JsonNode.Parse(Value.GetRawText()), JsonNode.Parse(other.Value.GetRawText()));
#endif
    }

    /// <summary>
    /// Returns the hash code for the current instance.
    /// </summary>
    /// <returns>The hash code for the current instance.</returns>
    /// <remarks>
    /// <para>The hash code is derived from <see cref="TypeDiscriminator"/> only, which is consistent with content-based equality.</para>
    /// </remarks>
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(TypeDiscriminator);
}
