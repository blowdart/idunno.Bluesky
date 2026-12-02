// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Text.Json;

using idunno.AtProto;
using idunno.AtProto.Space;

namespace Samples.AspNetCalendar;

/// <summary>Identifies an application's calendar access level.</summary>
public enum CalendarRole
{
    /// <summary>Grants no calendar access.</summary>
    None,
    /// <summary>Allows reading the shared calendar.</summary>
    Viewer,
    /// <summary>Also allows writing the user's own events.</summary>
    Editor,
    /// <summary>Also allows creating the Space and managing application grants.</summary>
    Owner
}

/// <summary>Persists grants for a single application instance and supplies live access decisions.</summary>
/// <param name="settings">The calendar identity and private grants path.</param>
/// <remarks>
/// <para>The configured authority is always the owner. Successful file replacement precedes publication of
/// a new immutable grant snapshot.</para>
/// <para>This local JSON store is for demonstration, not production. Its lock and in-memory snapshot are
/// process-local, so multiple instances can have stale grants or overwrite each other's changes. A real application
/// needs a transactional shared authorization store, such as a database, with appropriate access controls,
/// backups and auditing.</para>
/// </remarks>
public sealed class CalendarGrantStore(CalendarSettings settings) : IDisposable
{
    private readonly SemaphoreSlim _writes = new(1, 1);
    private ImmutableDictionary<string, CalendarRole> _roles = Load(settings);

    /// <summary>Gets a stable snapshot of the explicitly assigned roles.</summary>
    public IReadOnlyDictionary<string, CalendarRole> Grants => Volatile.Read(ref _roles);

    /// <summary>Finds the current application role without trusting cookie role claims.</summary>
    /// <param name="did">The authenticated account.</param>
    /// <returns>The current role, or no access for an unlisted account.</returns>
    public CalendarRole GetRole(Did did) => did == settings.Owner
        ? CalendarRole.Owner
        : Volatile.Read(ref _roles).GetValueOrDefault(did.Value, CalendarRole.None);

    /// <summary>Evaluates the same Space and account rules used by the PDS callback.</summary>
    /// <param name="space">The requested Space.</param>
    /// <param name="repo">The delegated account, if any.</param>
    /// <returns>The read and write grant for this calendar.</returns>
    public ManagedSpaceAccess GetAccess(SpaceAtUri space, Did? repo)
    {
        CalendarRole role = space == settings.Space && repo is not null ? GetRole(repo) : CalendarRole.None;
        return new ManagedSpaceAccess
        {
            Read = role is CalendarRole.Viewer or CalendarRole.Editor or CalendarRole.Owner,
            Write = role is CalendarRole.Editor or CalendarRole.Owner
        };
    }

    /// <summary>Durably changes a grant on behalf of the configured owner.</summary>
    /// <param name="actor">The authenticated administrator.</param>
    /// <param name="account">The account being granted or denied access.</param>
    /// <param name="role">The new role, including no access to revoke a grant.</param>
    /// <param name="cancellationToken">A token that can cancel persistence.</param>
    /// <returns><see langword="true"/> if persisted; otherwise, <see langword="false"/> for a forbidden change.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The role is not assignable.</exception>
    public async Task<bool> SetRoleAsync(
        Did actor,
        Did account,
        CalendarRole role,
        CancellationToken cancellationToken)
    {
        if (role is not (CalendarRole.None or CalendarRole.Viewer or CalendarRole.Editor))
        {
            throw new ArgumentOutOfRangeException(nameof(role));
        }

        if (actor != settings.Owner || account == settings.Owner)
        {
            return false;
        }

        await _writes.WaitAsync(cancellationToken);
        string temporaryPath = $"{settings.GrantsPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            ImmutableDictionary<string, CalendarRole> current = Volatile.Read(ref _roles);
            ImmutableDictionary<string, CalendarRole> next = role == CalendarRole.None
                ? current.Remove(account.Value)
                : current.SetItem(account.Value, role);
            Directory.CreateDirectory(Path.GetDirectoryName(settings.GrantsPath)!);
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(
                next.ToDictionary(),
                CalendarJsonContext.Default.DictionaryStringCalendarRole);
            // The write gate and snapshot are process-local. Replacing this file does not synchronize
            // other instances or provide a production authorization store.
            await File.WriteAllBytesAsync(temporaryPath, json, cancellationToken);
            File.Move(temporaryPath, settings.GrantsPath, overwrite: true);
            Volatile.Write(ref _roles, next);
            return true;
        }
        finally
        {
            try
            {
                File.Delete(temporaryPath);
            }
            finally
            {
                _writes.Release();
            }
        }
    }

    /// <summary>Releases the instance's write gate when the application stops.</summary>
    public void Dispose() => _writes.Dispose();

    /// <summary>Loads persisted grants, rejecting malformed or owner-changing content.</summary>
    /// <param name="settings">The immutable owner and storage location.</param>
    /// <returns>The validated initial grant snapshot.</returns>
    /// <exception cref="InvalidDataException">The grants file contains an invalid entry.</exception>
    private static ImmutableDictionary<string, CalendarRole> Load(CalendarSettings settings)
    {
        byte[] json;
        try
        {
            json = File.ReadAllBytes(settings.GrantsPath);
        }
        catch (FileNotFoundException)
        {
            return [];
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }

        Dictionary<string, CalendarRole> grants = JsonSerializer.Deserialize(
            json,
            CalendarJsonContext.Default.DictionaryStringCalendarRole) ??
            throw new InvalidDataException("The calendar grants file must contain an object.");
        foreach ((string did, CalendarRole role) in grants)
        {
            if (!Did.TryParse(did, out Did? parsed) || parsed == settings.Owner ||
                role is not (CalendarRole.Viewer or CalendarRole.Editor))
            {
                throw new InvalidDataException("The calendar grants file contains an invalid account or role.");
            }
        }

        return grants.ToImmutableDictionary(StringComparer.Ordinal);
    }
}
