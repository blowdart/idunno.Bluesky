// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Runtime.CompilerServices;

namespace idunno.Testing;

/// <summary>
/// Applies process-wide defaults to every test process, however it is started.
/// </summary>
/// <remarks>
/// <para>
///   <c>test/Directory.Build.targets</c> compiles this into every test project, so the defaults also apply to Visual Studio
///   runs, which no script can configure.
/// </para>
/// </remarks>
internal static class TestProcessDefaults
{
    private const string ReloadConfigOnChangeVariable = "DOTNET_hostBuilder__reloadConfigOnChange";

    /// <summary>
    /// Stops the hosts that tests build from watching their configuration files.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   No test reloads configuration from files, and each watcher can fault after its host disposes it, which the test
    ///   platform reports as an unobserved task exception. A value that is already set is left alone.
    /// </para>
    /// </remarks>
    [ModuleInitializer]
    internal static void Initialize()
    {
        if (Environment.GetEnvironmentVariable(ReloadConfigOnChangeVariable) is null)
        {
            Environment.SetEnvironmentVariable(ReloadConfigOnChangeVariable, "false");
        }
    }
}
