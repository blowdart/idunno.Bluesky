// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Reflection;
using System.Text.Json.Serialization.Metadata;

namespace idunno.Bluesky.Serialization.Test;

[ExcludeFromCodeCoverage]
public class SourceGenerationRegistrationAuditTests
{
    // Types whose names end in Request or Response but which are never serialized: the video results are projections
    // built from registered internal wire types, and InvalidJoinRequest is a typed error.
    private static readonly HashSet<Type> s_notSerialized =
    [
        typeof(InvalidJoinRequest),
        typeof(Video.AbortUploadResponse),
        typeof(Video.FinishUploadResponse),
    ];

    [Fact]
    public void EveryRequestAndResponseTypeHasSourceGeneratedMetadata()
    {
        Assembly assembly = typeof(BlueskyServer).Assembly;

        List<string> missing = [];

        foreach (Type type in assembly.GetTypes())
        {
            if (type.IsAbstract ||
                type.IsInterface ||
                type.IsGenericTypeDefinition ||
                type.IsEnum ||
                s_notSerialized.Contains(type) ||
                type.Namespace is null ||
                !type.Namespace.StartsWith("idunno.Bluesky", StringComparison.Ordinal) ||
                type.GetCustomAttribute<System.Runtime.CompilerServices.CompilerGeneratedAttribute>() is not null ||
                typeof(System.Text.Json.Serialization.JsonConverter).IsAssignableFrom(type) ||
                typeof(System.Text.Json.Serialization.JsonSerializerContext).IsAssignableFrom(type))
            {
                continue;
            }

            if (!type.Name.EndsWith("Request", StringComparison.Ordinal) &&
                !type.Name.EndsWith("Response", StringComparison.Ordinal))
            {
                continue;
            }

            if (!BlueskyServer.BlueskyJsonSerializerOptions.TryGetTypeInfo(type, out JsonTypeInfo? _))
            {
                missing.Add(type.FullName!);
            }
        }

        Assert.Empty(missing);
    }
}
