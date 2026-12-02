// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Parses and evaluates one OAuth space permission.</summary>
/// <remarks>
/// <para>Checks describe the supplied grant, not server authorization. An unresolved <c>self</c> authority matches
/// nothing unless the granting account's DID is supplied. Missing collections grant no write targets; this class
/// does not resolve a space declaration or infer collections omitted by an authorization server.</para>
/// </remarks>
public sealed class SpaceScope
{
    private const SpaceScopeActions AllActions = SpaceScopeActions.ReadSelf | SpaceScopeActions.Read |
        SpaceScopeActions.Create | SpaceScopeActions.Update | SpaceScopeActions.Delete;
    private const SpaceScopeManageOperations AllManagement = SpaceScopeManageOperations.Create |
        SpaceScopeManageOperations.Update | SpaceScopeManageOperations.Delete;

    /// <summary>Initializes a new instance of the <see cref="SpaceScope"/> class from validated parameters.</summary>
    private SpaceScope(
        string spaceType,
        string authority,
        string spaceKey,
        string[] collections,
        SpaceScopeActions actions,
        SpaceScopeManageOperations management)
    {
        SpaceType = spaceType;
        Authority = authority;
        SpaceKey = spaceKey;
        Collections = Array.AsReadOnly(collections);
        Actions = actions;
        Management = management;
    }

    /// <summary>Gets the space type NSID, or <c>*</c> for every type.</summary>
    public string SpaceType { get; }

    /// <summary>Gets the authority DID, <c>self</c>, or <c>*</c>.</summary>
    public string Authority { get; }

    /// <summary>Gets the space key, or <c>*</c> for every key.</summary>
    public string SpaceKey { get; }

    /// <summary>Gets the permitted write collections, with <c>*</c> meaning every collection.</summary>
    public IReadOnlyList<string> Collections { get; }

    /// <summary>Gets the permitted record actions.</summary>
    public SpaceScopeActions Actions { get; }

    /// <summary>Gets the permitted management operations.</summary>
    public SpaceScopeManageOperations Management { get; }

    /// <summary>Parses a single OAuth space scope.</summary>
    /// <param name="value">The scope to parse.</param>
    /// <returns>The parsed permission.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException">The scope syntax or a parameter is invalid.</exception>
    public static SpaceScope Parse(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return TryParse(value, out SpaceScope? scope) ? scope : throw new FormatException("Invalid space scope.");
    }

    /// <summary>Tries to parse a single OAuth space scope without inferring missing write permissions.</summary>
    /// <param name="value">The scope to parse.</param>
    /// <param name="scope">When this method returns, contains the permission if parsing succeeded.</param>
    /// <returns><see langword="true"/> if parsing succeeded; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(string? value, [NotNullWhen(true)] out SpaceScope? scope)
    {
        scope = null;
        if (string.IsNullOrEmpty(value) || value.Any(static c => c <= ' ' || c >= 127 || c == '#'))
        {
            return false;
        }

        string[] parts = value.Split('?', 2);
        string? type = parts[0].StartsWith("space:", StringComparison.Ordinal) ? parts[0][6..] : null;
        if (type is null && parts[0] != "space")
        {
            return false;
        }

        string authority = "self";
        string key = "*";
        List<string> collections = [];
        SpaceScopeActions actions = SpaceScopeActions.None;
        SpaceScopeManageOperations management = SpaceScopeManageOperations.None;
        HashSet<string> scalars = [];
        if (type is not null)
        {
            scalars.Add("spaceType");
        }

        foreach (string parameter in parts.Length == 2 ? parts[1].Split('&') : [])
        {
            string[] pair = parameter.Split('=', 2);
            if (pair.Length != 2 || !HasValidEscapes(pair[0]) || !HasValidEscapes(pair[1]))
            {
                return false;
            }

            string name = Uri.UnescapeDataString(pair[0].Replace('+', ' '));
            string item = Uri.UnescapeDataString(pair[1].Replace('+', ' '));
            if (name is "spaceType" or "authority" or "skey" && !scalars.Add(name))
            {
                return false;
            }

            switch (name)
            {
                case "spaceType":
                    type = item;
                    break;
                case "authority":
                    authority = item;
                    break;
                case "skey":
                    key = item;
                    break;
                case "collection" when item == "*" || Nsid.TryParse(item, out _):
                    collections.Add(item);
                    break;
                case "action":
                    SpaceScopeActions action = item switch
                    {
                        "read_self" => SpaceScopeActions.ReadSelf,
                        "read" => SpaceScopeActions.Read,
                        "create" => SpaceScopeActions.Create,
                        "update" => SpaceScopeActions.Update,
                        "delete" => SpaceScopeActions.Delete,
                        _ => SpaceScopeActions.None
                    };
                    if (action == SpaceScopeActions.None)
                    {
                        return false;
                    }

                    actions |= action;
                    break;
                case "manage":
                    SpaceScopeManageOperations operation = item switch
                    {
                        "create" => SpaceScopeManageOperations.Create,
                        "update" => SpaceScopeManageOperations.Update,
                        "delete" => SpaceScopeManageOperations.Delete,
                        _ => SpaceScopeManageOperations.None
                    };
                    if (operation == SpaceScopeManageOperations.None)
                    {
                        return false;
                    }

                    management |= operation;
                    break;
                default:
                    return false;
            }
        }

        if (type is null || type != "*" && !Nsid.TryParse(type, out _) ||
            authority is not ("*" or "self") && !Did.TryParse(authority, out _) ||
            key != "*" && !RecordKey.TryParse(key, out _))
        {
            return false;
        }

        scope = new SpaceScope(
            spaceType: type,
            authority: authority,
            spaceKey: key,
            collections: collections.Contains("*", StringComparer.Ordinal) ? ["*"] :
                [.. collections.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            actions: actions == SpaceScopeActions.None ? AllActions & ~SpaceScopeActions.ReadSelf : actions,
            management: management);
        return true;
    }

    /// <summary>Checks whether this grant permits all specified record actions in a space.</summary>
    /// <param name="space">The space to access.</param>
    /// <param name="actions">The actions to check.</param>
    /// <param name="collection">The write collection, required when checking write actions.</param>
    /// <param name="accountDid">The granting account's DID used to resolve <c>self</c>.</param>
    /// <returns><see langword="true"/> if every action is granted; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="space"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The space addresses a record, or a write action has no collection.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="actions"/> is empty or contains undefined flags.</exception>
    public bool Matches(
        SpaceAtUri space,
        SpaceScopeActions actions,
        Nsid? collection = null,
        Did? accountDid = null)
    {
        if (actions == SpaceScopeActions.None || (actions & ~AllActions) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(actions));
        }

        bool writes = (actions & (SpaceScopeActions.Create | SpaceScopeActions.Update | SpaceScopeActions.Delete)) != 0;
        if (writes && collection is null)
        {
            throw new ArgumentException("Write actions require a collection.", nameof(collection));
        }

        SpaceScopeActions granted = Actions.HasFlag(SpaceScopeActions.Read) ? Actions | SpaceScopeActions.ReadSelf : Actions;
        return MatchesSpace(space, accountDid) && (granted & actions) == actions &&
            (!writes || Collections.Contains("*", StringComparer.Ordinal) ||
                collection is not null && Collections.Contains(collection.ToString(), StringComparer.Ordinal));
    }

    /// <summary>Checks whether this grant permits all specified space-management operations.</summary>
    /// <param name="space">The space to manage.</param>
    /// <param name="operations">The management operations to check.</param>
    /// <param name="accountDid">The granting account's DID used to resolve <c>self</c>.</param>
    /// <returns><see langword="true"/> if every operation is granted; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="space"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The space addresses a record.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="operations"/> is empty or contains undefined flags.</exception>
    public bool MatchesManagement(SpaceAtUri space, SpaceScopeManageOperations operations, Did? accountDid = null)
    {
        if (operations == SpaceScopeManageOperations.None || (operations & ~AllManagement) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(operations));
        }

        return MatchesSpace(space, accountDid) && (Management & operations) == operations;
    }

    /// <summary>Checks a concrete target without treating an unresolved self authority as a wildcard.</summary>
    private bool MatchesSpace(SpaceAtUri space, Did? accountDid)
    {
        ArgumentNullException.ThrowIfNull(space);
        if (space.IsRecord)
        {
            throw new ArgumentException("A space reference is required.", nameof(space));
        }

        string? authority = Authority == "self" ? accountDid?.Value : Authority;
        return (SpaceType == "*" || SpaceType == space.SpaceType.ToString()) &&
            (authority == "*" || authority == space.SpaceDid.Value) &&
            (SpaceKey == "*" || SpaceKey == space.SpaceKey);
    }

    /// <summary>Rejects malformed percent escapes rather than interpreting them as literal scope characters.</summary>
    private static bool HasValidEscapes(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '%' && (i + 2 >= value.Length || !Uri.IsHexDigit(value[i + 1]) || !Uri.IsHexDigit(value[i + 2])))
            {
                return false;
            }
        }

        return true;
    }
}
