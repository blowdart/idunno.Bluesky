// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>
/// Builds an OAuth <c>space:</c> permission scope string for requesting access to AT Protocol spaces.
/// </summary>
/// <remarks>
/// <para>The built scope has the form <c>space:{spaceType}?authority=…&amp;skey=…&amp;collection=…&amp;action=…&amp;manage=…</c>.
/// Parameters equal to their protocol defaults are omitted. The authority defaults to <c>self</c>, the account being authorized,
/// and the space key defaults to any key.</para>
/// <para>Actions must be specified explicitly; <see cref="Build"/> does not fall back to the protocol's default of read and all write actions.
/// A scope that only grants management operations must still include an action, typically <see cref="SpaceScopeActions.ReadSelf"/>.</para>
/// <para>For a named space type with no collections specified, the authorization server may expand its declared collections for write actions.
/// A wildcard space type cannot be expanded this way.</para>
/// <para>Explicit authority DIDs containing percent escapes are not supported because the reference scope formatter cannot preserve them.
/// The same server limitation can affect a <c>self</c> scope when the authorized account's DID contains percent escapes.</para>
/// <para><see cref="Build"/> returns only the <c>space:</c> scope. Include the <c>atproto</c> scope separately when configuring OAuth.</para>
/// <para>Instances are not thread-safe.</para>
/// </remarks>
/// <example>
/// <code>
/// string scope = SpaceScopeBuilder.ForSpace(space)
///     .WithActions(SpaceScopeActions.Read)
///     .Build();
/// </code>
/// </example>
[Experimental("BSKYSpaces", UrlFormat = "https://bluesky.idunno.dev/docs/spaces.html")]
public sealed class SpaceScopeBuilder
{
    private const string Wildcard = "*";
    private const string SelfAuthority = "self";

    private const SpaceScopeActions AllActions =
        SpaceScopeActions.ReadSelf | SpaceScopeActions.Read | SpaceScopeActions.Create | SpaceScopeActions.Update | SpaceScopeActions.Delete;

    private const SpaceScopeActions DefaultActions =
        SpaceScopeActions.Read | SpaceScopeActions.Create | SpaceScopeActions.Update | SpaceScopeActions.Delete;

    private const SpaceScopeManageOperations AllManageOperations =
        SpaceScopeManageOperations.Create | SpaceScopeManageOperations.Update | SpaceScopeManageOperations.Delete;

    private readonly string _spaceType;
#pragma warning disable IDE0028 // Preserve the ordinal comparer without newer collection-expression syntax.
    private readonly SortedSet<string> _collections = new(StringComparer.Ordinal);
#pragma warning restore IDE0028
    private string _authority = SelfAuthority;
    private string _spaceKey = Wildcard;
    private bool _anyCollection;
    private SpaceScopeActions _actions;
    private SpaceScopeManageOperations _manage;

    /// <summary>
    /// Initializes a new instance of the <see cref="SpaceScopeBuilder"/> class for a space type, or <c>*</c> for any space type.
    /// </summary>
    /// <param name="spaceType">The validated space type NSID, or <c>*</c>.</param>
    private SpaceScopeBuilder(string spaceType) => _spaceType = spaceType;

    /// <summary>
    /// Creates a builder for a scope that is limited to a single space.
    /// </summary>
    /// <param name="space">The space reference, which provides the space type, authority and key.</param>
    /// <returns>A builder for the specified space.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="space"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="space"/> addresses a record rather than a space.</exception>
    public static SpaceScopeBuilder ForSpace(SpaceAtUri space)
    {
        ArgumentNullException.ThrowIfNull(space);

        if (space.IsRecord)
        {
            throw new ArgumentException("The URI addresses a record rather than a space.", nameof(space));
        }

        return new SpaceScopeBuilder(space.SpaceType.ToString())
        {
            _authority = space.SpaceDid.ToString(),
            _spaceKey = space.SpaceKey
        };
    }

    /// <summary>
    /// Creates a builder for a scope covering spaces of the specified type.
    /// </summary>
    /// <param name="spaceType">The space type NSID.</param>
    /// <returns>A builder for the specified space type.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="spaceType"/> is <see langword="null"/>.</exception>
    public static SpaceScopeBuilder ForSpaceType(Nsid spaceType)
    {
        ArgumentNullException.ThrowIfNull(spaceType);
        return new SpaceScopeBuilder(spaceType.ToString());
    }

    /// <summary>
    /// Creates a builder for a scope covering spaces of any type.
    /// </summary>
    /// <returns>A builder for any space type.</returns>
    public static SpaceScopeBuilder ForAnySpaceType() => new(Wildcard);

    /// <summary>
    /// Limits the scope to spaces whose authority is the specified DID.
    /// </summary>
    /// <param name="authority">The DID of the space authority.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="authority"/> is <see langword="null"/>.</exception>
    public SpaceScopeBuilder WithAuthority(Did authority)
    {
        ArgumentNullException.ThrowIfNull(authority);
        _authority = authority.ToString();
        return this;
    }

    /// <summary>
    /// Limits the scope to spaces whose authority is the account being authorized. This is the default.
    /// </summary>
    /// <returns>This builder.</returns>
    public SpaceScopeBuilder WithSelfAuthority()
    {
        _authority = SelfAuthority;
        return this;
    }

    /// <summary>
    /// Allows spaces with any authority.
    /// </summary>
    /// <returns>This builder.</returns>
    public SpaceScopeBuilder WithAnyAuthority()
    {
        _authority = Wildcard;
        return this;
    }

    /// <summary>
    /// Limits the scope to spaces with the specified space key.
    /// </summary>
    /// <param name="spaceKey">The space key, for example <c>self</c>.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="spaceKey"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="spaceKey"/> is not a valid space key.</exception>
    public SpaceScopeBuilder WithSpaceKey(string spaceKey)
    {
        ArgumentNullException.ThrowIfNull(spaceKey);

        if (!RecordKey.TryParse(spaceKey, out _))
        {
            throw new ArgumentException($"{spaceKey} is not a valid space key.", nameof(spaceKey));
        }

        _spaceKey = spaceKey;
        return this;
    }

    /// <summary>
    /// Allows spaces with any space key. This is the default.
    /// </summary>
    /// <returns>This builder.</returns>
    public SpaceScopeBuilder WithAnySpaceKey()
    {
        _spaceKey = Wildcard;
        return this;
    }

    /// <summary>
    /// Adds collections that write actions may target.
    /// </summary>
    /// <param name="collections">The collection NSIDs to add.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="collections"/> or one of its elements is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>Each call adds to the previously specified collections, and duplicates are ignored. The granted collections do not restrict read actions.</para>
    /// </remarks>
    public SpaceScopeBuilder WithCollections(params Nsid[] collections)
    {
        ArgumentNullException.ThrowIfNull(collections);

        if (Array.Exists(collections, static collection => collection is null))
        {
            throw new ArgumentNullException(nameof(collections), "The collections must not contain null values.");
        }

        foreach (Nsid collection in collections)
        {
            _collections.Add(collection.ToString());
        }

        return this;
    }

    /// <summary>
    /// Allows write actions to target any collection.
    /// </summary>
    /// <returns>This builder.</returns>
    /// <remarks>
    /// <para>This overrides any collections added with <see cref="WithCollections(Nsid[])"/>.</para>
    /// </remarks>
    public SpaceScopeBuilder WithAnyCollection()
    {
        _anyCollection = true;
        return this;
    }

    /// <summary>
    /// Adds the record actions granted by the scope.
    /// </summary>
    /// <param name="actions">The actions to add.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="actions"/> contains an undefined value.</exception>
    /// <remarks>
    /// <para>Each call adds to the previously specified actions.</para>
    /// </remarks>
    public SpaceScopeBuilder WithActions(SpaceScopeActions actions)
    {
        if ((actions & ~AllActions) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(actions), actions, "The value contains undefined actions.");
        }

        _actions |= actions;
        return this;
    }

    /// <summary>
    /// Adds the space management operations granted by the scope.
    /// </summary>
    /// <param name="operations">The management operations to add.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="operations"/> contains an undefined value.</exception>
    /// <remarks>
    /// <para>Each call adds to the previously specified management operations.</para>
    /// </remarks>
    public SpaceScopeBuilder WithManageOperations(SpaceScopeManageOperations operations)
    {
        if ((operations & ~AllManageOperations) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(operations), operations, "The value contains undefined management operations.");
        }

        _manage |= operations;
        return this;
    }

    /// <summary>
    /// Builds the <c>space:</c> scope string.
    /// </summary>
    /// <returns>The scope string.</returns>
    /// <exception cref="InvalidOperationException">No actions have been specified.</exception>
    /// <exception cref="NotSupportedException">The authority DID contains percent escapes that the reference scope formatter cannot preserve.</exception>
    public string Build()
    {
        if (_actions == SpaceScopeActions.None)
        {
            throw new InvalidOperationException("At least one action must be specified.");
        }

        if (_authority.Contains('%', StringComparison.Ordinal))
        {
            throw new NotSupportedException("Explicit authority DIDs containing percent escapes cannot be represented safely by the reference scope formatter.");
        }

        StringBuilder scope = new("space:");
        scope.Append(_spaceType);

        List<(string Name, string Value)> parameters = [];

        if (_authority != SelfAuthority)
        {
            parameters.Add(("authority", _authority));
        }

        if (_spaceKey != Wildcard)
        {
            parameters.Add(("skey", _spaceKey));
        }

        if (_anyCollection)
        {
            parameters.Add(("collection", Wildcard));
        }
        else
        {
            foreach (string collection in _collections)
            {
                parameters.Add(("collection", collection));
            }
        }

        if (_actions != DefaultActions)
        {
            AddIfSet(parameters, "action", _actions, SpaceScopeActions.ReadSelf, "read_self");
            AddIfSet(parameters, "action", _actions, SpaceScopeActions.Read, "read");
            AddIfSet(parameters, "action", _actions, SpaceScopeActions.Create, "create");
            AddIfSet(parameters, "action", _actions, SpaceScopeActions.Update, "update");
            AddIfSet(parameters, "action", _actions, SpaceScopeActions.Delete, "delete");
        }

        AddIfSet(parameters, "manage", _manage, SpaceScopeManageOperations.Create, "create");
        AddIfSet(parameters, "manage", _manage, SpaceScopeManageOperations.Update, "update");
        AddIfSet(parameters, "manage", _manage, SpaceScopeManageOperations.Delete, "delete");

        for (int i = 0; i < parameters.Count; i++)
        {
            scope.Append(i == 0 ? '?' : '&');
            scope.Append(parameters[i].Name);
            scope.Append('=');
            AppendEncoded(scope, parameters[i].Value);
        }

        return scope.ToString();
    }

    /// <summary>
    /// Adds a parameter when <paramref name="flag"/> is set in <paramref name="values"/>.
    /// </summary>
    /// <typeparam name="TEnum">The flags enumeration type.</typeparam>
    /// <param name="parameters">The parameter list to add to.</param>
    /// <param name="name">The parameter name.</param>
    /// <param name="values">The flags that are set.</param>
    /// <param name="flag">The flag to test.</param>
    /// <param name="value">The parameter value to add when the flag is set.</param>
    private static void AddIfSet<TEnum>(List<(string Name, string Value)> parameters, string name, TEnum values, TEnum flag, string value)
        where TEnum : struct, Enum
    {
        if (values.HasFlag(flag))
        {
            parameters.Add((name, value));
        }
    }

    /// <summary>
    /// Appends a query parameter value, percent-encoding the characters the AT Protocol OAuth scope syntax requires to be encoded.
    /// </summary>
    /// <param name="builder">The builder to append to.</param>
    /// <param name="value">The validated value to append.</param>
    /// <remarks>
    /// <para>This matches the reference implementation, which form-encodes values and then restores <c>: / + , @ %</c>.
    /// Characters such as <c>~</c> in a space key are encoded.</para>
    /// </remarks>
    private static void AppendEncoded(StringBuilder builder, string value)
    {
        foreach (byte b in Encoding.UTF8.GetBytes(value))
        {
            char c = (char)b;
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '*' or ':' or '/' or '+' or ',' or '@' or '%')
            {
                builder.Append(c);
            }
            else
            {
                builder.Append('%').Append(b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
            }
        }
    }
}
