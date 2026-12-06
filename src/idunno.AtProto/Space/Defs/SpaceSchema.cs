// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

using idunno.AtProto.Repo;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Describes local schema validation independently of record integrity verification.</summary>
public enum SpaceRecordValidity
{
    /// <summary>No schema is registered for the collection.</summary>
    UnknownCollection,

    /// <summary>The record matches its collection discriminator, serializer metadata and supplied validator.</summary>
    Valid,

    /// <summary>The record fails discriminator, deserialization or supplied validation checks.</summary>
    Invalid
}

/// <summary>Contains a record's local schema classification without discarding its raw data.</summary>
public sealed class SpaceRecordValidation
{
    /// <summary>Initializes a new instance of the <see cref="SpaceRecordValidation"/> class.</summary>
    internal SpaceRecordValidation(SpaceRecordValidity validity, AtProtoRecord? value, IEnumerable<ValidationResult> errors)
    {
        Validity = validity;
        Value = value;
        Errors = Array.AsReadOnly(errors.ToArray());
    }

    /// <summary>Gets the local schema classification.</summary>
    public SpaceRecordValidity Validity { get; }

    /// <summary>Gets the deserialized record only when it passes every supplied validation check.</summary>
    public AtProtoRecord? Value { get; }

    /// <summary>Gets the validation failures, or an empty list for valid or unknown collections.</summary>
    public IReadOnlyList<ValidationResult> Errors { get; }

    /// <summary>Gets the classification used when a collection has no registered schema.</summary>
    internal static SpaceRecordValidation Unknown { get; } = new(SpaceRecordValidity.UnknownCollection, null, []);
}

/// <summary>Defines deserialization and explicit validation for a space-record collection.</summary>
public abstract class SpaceRecordSchema
{
    /// <summary>Initializes a new instance of the <see cref="SpaceRecordSchema"/> class.</summary>
    private protected SpaceRecordSchema(Nsid collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        Collection = collection;
    }

    /// <summary>Gets the collection NSID and required record <c>$type</c>.</summary>
    public Nsid Collection { get; }

    /// <summary>Classifies a record using its original discriminator and the supplied schema validator.</summary>
    /// <param name="value">The original record value.</param>
    /// <returns>The validation result, including errors without dropping invalid data from its caller's enumeration.</returns>
    public SpaceRecordValidation Classify(JsonElement value)
    {
        if (value.ValueKind is not JsonValueKind.Object ||
            !value.TryGetProperty("$type", out JsonElement type) ||
            type.ValueKind is not JsonValueKind.String || type.GetString() != Collection.ToString())
        {
            return new SpaceRecordValidation(
                validity: SpaceRecordValidity.Invalid,
                value: null,
                errors: [new ValidationResult("The record $type must equal its collection.", ["$type"])]);
        }

        return ClassifyCore(value);
    }

    /// <summary>Deserializes and validates a record after its collection discriminator has been checked.</summary>
    private protected abstract SpaceRecordValidation ClassifyCore(JsonElement value);
}

/// <summary>Defines source-generation-safe deserialization and explicit validation for a typed collection.</summary>
/// <typeparam name="TRecord">The record type represented by the collection.</typeparam>
/// <remarks>
/// <para>Deserialization is not lexicon validation. The required validator must implement the application's
/// lexicon constraints, including nested values. Validators can be called concurrently during whole-space reads.</para>
/// </remarks>
public sealed class SpaceRecordSchema<TRecord> : SpaceRecordSchema where TRecord : AtProtoRecord
{
    private readonly JsonTypeInfo<TRecord> _typeInfo;
    private readonly Func<TRecord, IEnumerable<ValidationResult>> _validate;

    /// <summary>Initializes a new instance of the <see cref="SpaceRecordSchema{TRecord}"/> class.</summary>
    /// <param name="collection">The collection NSID and required record discriminator.</param>
    /// <param name="typeInfo">The source-generated serializer metadata for the record.</param>
    /// <param name="validate">The validator returning every applicable lexicon or application validation failure.</param>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    public SpaceRecordSchema(
        Nsid collection,
        JsonTypeInfo<TRecord> typeInfo,
        Func<TRecord, IEnumerable<ValidationResult>> validate) : base(collection)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(validate);
        _typeInfo = typeInfo;
        _validate = validate;
    }

    /// <summary>Deserializes a record only when its discriminator and supplied validation checks pass.</summary>
    /// <param name="value">The original record value.</param>
    /// <returns>The validated typed record.</returns>
    /// <exception cref="ValidationException">The record is invalid.</exception>
    public TRecord Deserialize(JsonElement value)
    {
        SpaceRecordValidation result = Classify(value);
        return result.Value is TRecord record ? record :
            throw new ValidationException(string.Join("; ", result.Errors.Select(error => error.ErrorMessage)));
    }

    /// <inheritdoc/>
    private protected override SpaceRecordValidation ClassifyCore(JsonElement value)
    {
        TRecord? record;
        try
        {
            record = value.Deserialize(_typeInfo);
        }
        catch (JsonException exception)
        {
            return new SpaceRecordValidation(
                validity: SpaceRecordValidity.Invalid,
                value: null,
                errors: [new ValidationResult(exception.Message)]);
        }

        ValidationResult[] errors = record is null ? [new ValidationResult("The record value cannot be null.")] : [.. _validate(record)];
        return new SpaceRecordValidation(
            validity: errors.Length == 0 ? SpaceRecordValidity.Valid : SpaceRecordValidity.Invalid,
            value: errors.Length == 0 ? record : null,
            errors: errors);
    }
}

/// <summary>Defines an immutable collection-schema registry for a space.</summary>
public sealed class SpaceSchema
{
    private readonly Dictionary<Nsid, SpaceRecordSchema> _collections;

    /// <summary>Initializes a new instance of the <see cref="SpaceSchema"/> class.</summary>
    /// <param name="collections">The schemas for the space's collections.</param>
    /// <exception cref="ArgumentNullException">The collection or one of its entries is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A collection is registered more than once.</exception>
    public SpaceSchema(params SpaceRecordSchema[] collections)
    {
        ArgumentNullException.ThrowIfNull(collections);
        _collections = [];
        foreach (SpaceRecordSchema schema in collections)
        {
            ArgumentNullException.ThrowIfNull(schema);
            _collections.Add(schema.Collection, schema);
        }
    }

    /// <summary>Classifies a record without confusing an unknown collection with an invalid known record.</summary>
    /// <param name="collection">The record collection.</param>
    /// <param name="value">The original record value.</param>
    /// <returns>The known collection's validation result, or an unknown-collection classification.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="collection"/> is <see langword="null"/>.</exception>
    public SpaceRecordValidation Classify(Nsid collection, JsonElement value)
    {
        ArgumentNullException.ThrowIfNull(collection);
        return _collections.TryGetValue(collection, out SpaceRecordSchema? schema) ?
            schema.Classify(value) : SpaceRecordValidation.Unknown;
    }
}
