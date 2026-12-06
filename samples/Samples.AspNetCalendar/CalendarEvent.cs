// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto;
using idunno.AtProto.Repo;

namespace Samples.AspNetCalendar;

/// <summary>Models the calendar fields edited here while retaining other applications' event fields.</summary>
/// <param name="Name">The event name.</param>
/// <param name="CreatedAt">The original creation timestamp.</param>
/// <param name="StartsAt">The optional scheduled start.</param>
[JsonPolymorphic]
[JsonDerivedType(typeof(CalendarEvent), "community.lexicon.calendar.event")]
public record CalendarEvent(
    [property: JsonRequired] string Name,
    [property: JsonRequired] DateTimeOffset CreatedAt,
    DateTimeOffset? StartsAt) : AtProtoRecord;

/// <summary>Associates an event with its Space, authenticated repository and record key.</summary>
/// <param name="Space">The shared calendar Space.</param>
/// <param name="Author">The writer DID.</param>
/// <param name="Key">The record key.</param>
/// <param name="Value">The event fields.</param>
public sealed record CalendarEntry(SpaceAtUri Space, Did Author, RecordKey Key, CalendarEvent Value)
{
    /// <summary>Gets the verified handle for the writer, if it could be resolved.</summary>
    public Handle? AuthorHandle { get; init; }

    /// <summary>Gets the verified handle prefixed with <c>@</c>, or the writer DID when no handle is verified.</summary>
    public string AuthorDisplay => AuthorHandle is { IsValid: true } handle ? $"@{handle}" : Author.Value;

    /// <summary>Gets the event's full Space record URI.</summary>
    public SpaceAtUri Uri => new(
        spaceDid: Space.SpaceDid,
        spaceType: Space.SpaceType,
        spaceKey: Space.SpaceKey,
        authorDid: Author,
        collection: CalendarService.EventCollection,
        recordKey: Key);
}

/// <summary>Provides source-generated serialization for records and durable application state.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(CalendarEvent))]
[JsonSerializable(typeof(AtProtoRepositoryRecord<CalendarEvent>))]
[JsonSerializable(typeof(Dictionary<string, CalendarRole>))]
public sealed partial class CalendarJsonContext : JsonSerializerContext;
