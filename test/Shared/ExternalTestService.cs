// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using Xunit.Sdk;

namespace idunno.Test;

/// <summary>
/// Reads the connection settings for the disposable databases and Redis servers some tests run against.
/// </summary>
/// <remarks>
/// <para>
///   <c>test.ps1</c> and the CI workflows provision the servers, set their connection variables, and set
///   <see cref="RequireVariable"/> to <c>true</c>, so a missing connection variable fails the run rather than silently skipping
///   the tests. Without <see cref="RequireVariable"/>, for example in Visual Studio's Test Explorer or a plain <c>dotnet test</c>,
///   the tests are skipped instead.
/// </para>
/// </remarks>
internal static class ExternalTestService
{
    /// <summary>
    /// The environment variable that, when <c>true</c>, makes a missing connection variable fail the test instead of skipping it.
    /// </summary>
    internal const string RequireVariable = "IDUNNO_TEST_REQUIRE_EXTERNAL_SERVICES";

    /// <summary>
    /// Gets the connection setting held in <paramref name="variable"/>, skipping the current test if it is not set.
    /// </summary>
    /// <param name="variable">The environment variable holding the connection setting.</param>
    /// <param name="description">What the variable should be set to, for example "a disposable Redis server".</param>
    /// <returns>The connection setting.</returns>
    /// <exception cref="InvalidOperationException">The connection variable is missing and <see cref="RequireVariable"/> is <c>true</c>.</exception>
    /// <exception cref="SkipException">The connection variable is missing and external services are optional.</exception>
    internal static string GetConnection(string variable, string description)
    {
        string? value = Environment.GetEnvironmentVariable(variable);
        if (!string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        string message = $"Set {variable} to {description}.";
        if (string.Equals(Environment.GetEnvironmentVariable(RequireVariable), "true", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"{message} {RequireVariable} is true, so these tests must not skip.");
        }

        throw SkipException.ForSkip($"{message} test.ps1 provisions disposable servers and sets it.");
    }
}
