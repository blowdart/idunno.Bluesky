// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using StackExchange.Redis;

namespace idunno.Bluesky.AspNet.Authentication.Redis.Test;

/// <summary>
/// Provides shared connections to the disposable Redis servers the test run provisions.
/// </summary>
/// <remarks>
/// <para>
///   The tests never skip. <c>test.ps1</c> and the CI workflow start a standalone server and a single node cluster, and set
///   the connection variables, so a missing variable means the run is misconfigured rather than that Redis is optional.
/// </para>
/// </remarks>
internal static class RedisTestServer
{
    internal const string StandaloneVariable = "AUTH_TEST_REDIS_CONNECTION";
    internal const string ClusterVariable = "AUTH_TEST_REDIS_CLUSTER_CONNECTION";

    private static readonly Lazy<Task<ConnectionMultiplexer>> s_standalone = new(() => Connect(StandaloneVariable));
    private static readonly Lazy<Task<ConnectionMultiplexer>> s_cluster = new(() => Connect(ClusterVariable));

    /// <summary>
    /// Gets the connection to the standalone server.
    /// </summary>
    internal static Task<ConnectionMultiplexer> Standalone => s_standalone.Value;

    /// <summary>
    /// Gets the connection to the cluster, which rejects any multi-key command whose keys hash to different slots.
    /// </summary>
    internal static Task<ConnectionMultiplexer> Cluster => s_cluster.Value;

    /// <summary>
    /// Creates a key prefix unique to one test, so tests running in parallel against the same server cannot see each other's keys.
    /// </summary>
    /// <remarks>
    /// <para>The prefix deliberately contains no braces, which would become a hash tag and hide cross-slot key layouts.</para>
    /// </remarks>
    internal static string UniqueInstanceName() => $"idunno:test:{Guid.NewGuid():N}:";

    private static async Task<ConnectionMultiplexer> Connect(string variable)
    {
        string configuration = Environment.GetEnvironmentVariable(variable)
            ?? throw new InvalidOperationException($"Set {variable} to a disposable Redis server. Redis store tests never skip.");

        return await ConnectionMultiplexer.ConnectAsync(configuration).ConfigureAwait(false);
    }
}