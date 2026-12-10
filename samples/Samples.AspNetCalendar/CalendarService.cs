// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;
using System.Text.Json;

using idunno.AtProto;
using idunno.AtProto.Repo;
using idunno.AtProto.Space;
using idunno.Bluesky;

namespace Samples.AspNetCalendar;

/// <summary>Reads authenticated snapshots and writes only the signed-in account's calendar records.</summary>
/// <param name="agent">The request-scoped authenticated agent.</param>
/// <param name="settings">The calendar identity.</param>
/// <param name="grants">The current application grants.</param>
/// <param name="clock">The event creation clock.</param>
/// <param name="didHandleResolver">The resolver for verified author handles.</param>
public sealed class CalendarService(
    BlueskyAgent agent,
    CalendarSettings settings,
    CalendarGrantStore grants,
    TimeProvider clock,
    IDidHandleResolver didHandleResolver)
{
    /// <summary>Gets the community calendar event collection.</summary>
    public static Nsid EventCollection { get; } = new("community.lexicon.calendar.event");

    /// <summary>Gets the source-generated options for custom calendar records.</summary>
    public static JsonSerializerOptions RecordOptions { get; } = AtProtoJsonSerializerOptions.Create(options =>
    {
        options.RespectNullableAnnotations = true;
        options.TypeInfoResolverChain.Insert(0, CalendarJsonContext.Default);
    });

    /// <summary>Creates the configured managed Space, or verifies an existing Space without changing its policy.</summary>
    /// <param name="cancellationToken">A token that can cancel PDS requests.</param>
    /// <returns>A task representing the setup operation.</returns>
    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        RequireRole(CalendarRole.Owner);
        AtProtoHttpResult<SpaceDescription> existing = await agent.GetSpace(settings.Space, cancellationToken: cancellationToken);
        if (existing.Succeeded)
        {
            if (existing.Result.Policy is not ManagedSpacePolicy policy ||
                policy.ManagingApp != settings.ManagingApp.ToString())
            {
                throw new InvalidDataException("This calendar already exists with a different policy. No policy was changed.");
            }

            return;
        }

        if (existing.AtErrorDetail is not SpaceNotFound)
        {
            RequireSuccess(existing, "Read calendar policy");
        }

        AtProtoHttpResult<SpaceAtUri> created = await agent.CreateSpace(
            spaceType: settings.Space.SpaceType,
            policy: new ManagedSpacePolicy { ManagingApp = settings.ManagingApp.ToString(), PublishPolicy = false },
            skey: new RecordKey(settings.Space.SpaceKey),
            cancellationToken: cancellationToken);
        SpaceAtUri actual = RequireSuccess(created, "Create calendar");
        if (actual != settings.Space)
        {
            throw new InvalidDataException("The PDS returned a different Space. Check the authority's Spaces before retrying.");
        }
    }

    /// <summary>Stages each writer's records until its complete snapshot and authenticated commit are verified.</summary>
    /// <param name="cancellationToken">A token that can cancel reads.</param>
    /// <returns>The authenticated events, sorted by start time.</returns>
    /// <remarks><para>The writer listing is not authenticated for completeness. The sample fetches fresh snapshots
    /// on every page load, caps the writer count at 100 and records per writer at 10,000, and does not implement a sync daemon.</para></remarks>
    public async Task<IReadOnlyList<CalendarEntry>> ReadAsync(CancellationToken cancellationToken)
    {
        RequireRole(CalendarRole.Viewer);
        await using SpaceSession session = agent.BeginSpaceSession(settings.Space);
        HashSet<Did> writers = [];
        string? cursor = null;
        int pages = 0;
        do
        {
            if (++pages > 100)
            {
                throw new InvalidDataException("The writer listing exceeded this sample's page limit.");
            }

            PagedReadOnlyCollection<SpaceWriterUpdate> updates = RequireSuccess(
                await session.ListWriters(limit: 100, cursor: cursor, cancellationToken: cancellationToken),
                "List calendar writers");
            foreach (SpaceWriterUpdate update in updates)
            {
                if (update is SpaceRepoRemoved)
                {
                    writers.Remove(update.Repo);
                }
                else
                {
                    writers.Add(update.Repo);
                }
            }

            if (writers.Count > 100)
            {
                throw new InvalidDataException("This sample supports at most 100 calendar writers.");
            }

            cursor = updates.Cursor;
        }
        while (cursor is not null);

        List<CalendarEntry> result = [];
        foreach (Did writer in writers)
        {
            await using SpaceRepoReader reader = RequireSuccess(
                await session.GetRepo(writer, cancellationToken),
                "Read calendar snapshot");
            List<CalendarEntry> staged = [];
            int recordCount = 0;
            await foreach (SpaceRepoRecord record in reader.ReadRecordsAsync(cancellationToken))
            {
                if (++recordCount > 10_000)
                {
                    throw new InvalidDataException("A repository exceeded this sample's record limit.");
                }

                if (record.Collection == EventCollection)
                {
                    CalendarEvent value = record.Value.Deserialize<CalendarEvent>(RecordOptions) ??
                        throw new InvalidDataException("A calendar event has no value.");
                    if (string.IsNullOrWhiteSpace(value.Name))
                    {
                        throw new InvalidDataException("A calendar event has no name.");
                    }

                    staged.Add(new CalendarEntry(settings.Space, writer, record.Rkey, value));
                }
            }

            if (!reader.IsIntegrityVerified || !reader.IsCommitAuthenticated)
            {
                throw new InvalidDataException("The calendar snapshot was not fully authenticated.");
            }

            if (staged.Count > 0)
            {
                Handle authorHandle = await didHandleResolver.ResolveHandleAsync(writer, cancellationToken);
                result.AddRange(staged.Select(entry => entry with { AuthorHandle = authorHandle.IsValid ? authorHandle : null }));
            }
        }

        return [.. result.OrderBy(entry => entry.Value.StartsAt ?? DateTimeOffset.MaxValue)];
    }

    /// <summary>Creates an event in the current account's repository, never a caller-selected author's repository.</summary>
    /// <param name="name">The validated event name.</param>
    /// <param name="startsAt">The explicit-offset start time.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>A task representing the write.</returns>
    public async Task CreateAsync(string name, DateTimeOffset startsAt, CancellationToken cancellationToken)
    {
        RequireRole(CalendarRole.Editor);
        RequireSuccess(
            await agent.CreateSpaceRecord(
                space: settings.Space,
                record: new CalendarEvent(name, clock.GetUtcNow(), startsAt),
                jsonSerializerOptions: RecordOptions,
                collection: EventCollection,
                rkey: TimestampIdentifier.Next(),
                validate: null,
                cancellationToken: cancellationToken),
            "Create event");
    }

    /// <summary>Updates the signed-in author's event, retaining its creation time and unedited fields.</summary>
    /// <param name="key">The event key in the signed-in account's repository.</param>
    /// <param name="name">The validated replacement name.</param>
    /// <param name="startsAt">The replacement start time.</param>
    /// <param name="cancellationToken">A token that can cancel requests.</param>
    /// <returns>A task representing the update.</returns>
    /// <remarks><para>The alpha Space API has no swap-record precondition; concurrent updates are last-writer-wins.</para></remarks>
    public async Task UpdateAsync(
        RecordKey key,
        string name,
        DateTimeOffset startsAt,
        CancellationToken cancellationToken)
    {
        Did author = RequireRole(CalendarRole.Editor);
        SpaceAtUri uri = new(
            spaceDid: settings.Owner,
            spaceType: settings.Space.SpaceType,
            spaceKey: settings.Space.SpaceKey,
            authorDid: author,
            collection: EventCollection,
            recordKey: key);
        await using SpaceSession session = agent.BeginSpaceSession(settings.Space);
        AtProtoRepositoryRecord current = RequireSuccess(await session.GetRecord(uri, cancellationToken), "Read event for editing");
        CalendarEvent original = current.Value?.Deserialize<CalendarEvent>(RecordOptions) ??
            throw new InvalidDataException("The event to update has no value.");
        RequireSuccess(
            await agent.PutSpaceRecord(
                space: settings.Space,
                record: original with { Name = name, StartsAt = startsAt },
                jsonSerializerOptions: RecordOptions,
                collection: EventCollection,
                rkey: key,
                validate: null,
                cancellationToken: cancellationToken),
            "Update event");
    }

    /// <summary>Deletes an event only from the signed-in account's repository.</summary>
    /// <param name="key">The event key in that account's repository.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>A task representing the deletion.</returns>
    public async Task DeleteAsync(RecordKey key, CancellationToken cancellationToken)
    {
        RequireRole(CalendarRole.Editor);
        RequireSuccess(
            await agent.DeleteSpaceRecord(
                space: settings.Space,
                collection: EventCollection,
                rkey: key,
                cancellationToken: cancellationToken),
            "Delete event");
    }

    /// <summary>Checks live grants against the agent actually issuing the request.</summary>
    /// <param name="minimum">The minimum role accepted.</param>
    /// <returns>The authorized author's DID.</returns>
    /// <exception cref="CalendarAccessDeniedException">The authenticated agent does not have the required role.</exception>
    private Did RequireRole(CalendarRole minimum)
    {
        if (agent.Credentials?.Did is not Did did || grants.GetRole(did) < minimum)
        {
            throw new CalendarAccessDeniedException();
        }

        return did;
    }

    /// <summary>Surfaces an HTTP failure instead of displaying an empty calendar or claiming a write succeeded.</summary>
    /// <typeparam name="T">The endpoint's result type.</typeparam>
    /// <param name="response">The SDK result.</param>
    /// <param name="operation">The operation label, without record data or credentials.</param>
    /// <returns>The successful endpoint value.</returns>
    /// <exception cref="CalendarRequestException">The PDS rejected the operation.</exception>
    private static T RequireSuccess<T>(AtProtoHttpResult<T> response, string operation)
    {
        if (!response.Succeeded)
        {
            throw new CalendarRequestException(operation, response.StatusCode);
        }

        return response.Result;
    }
}

/// <summary>Reports a rejected PDS request without embedding its potentially private response body.</summary>
/// <param name="operation">The sample operation.</param>
/// <param name="statusCode">The HTTP outcome.</param>
internal sealed class CalendarRequestException(string operation, HttpStatusCode statusCode)
    : Exception($"{operation} failed (HTTP {(int)statusCode}).");

/// <summary>Distinguishes an application-role denial from operating-system storage permission errors.</summary>
internal sealed class CalendarAccessDeniedException()
    : UnauthorizedAccessException("The current account does not have the required calendar role.");
