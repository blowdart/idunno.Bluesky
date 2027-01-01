<#
.SYNOPSIS
Runs the clean Debug build and full test suite against disposable databases.

.DESCRIPTION
Requires PowerShell 7 and a running Linux container engine. Creates unique, loopback-only PostgreSQL 17 and
MySQL 8.4 servers, plus a standalone Redis 7.4 server and a single node Redis 7.4 cluster, with temporary
storage and generated passwords, verifies authenticated access from the test runner, runs every
test project and framework, and removes only this run's containers in finally.
Runs PostgreSQL and other tests first, then MySQL-named tests, so the two providers do not compete during the suite.
These passes run one test application at a time, with the default test parallelism inside each. The Redis tests run
last in a pass of their own, because on a shared machine starting every test application at once could delay Redis
replies past the client timeout.
Logs, the build binary log, JUnit results, and elapsed times are retained under the ignored .artifacts/test-runs directory.
Both database servers permit up to 500 connections to accommodate concurrent test fixtures across frameworks.
The build uses default MSBuild parallelism and shared compilation. By default it is incremental and skips analyzers;
pass -Full for the clean, analyzer-enabled Debug build that matches CI. Each database container is limited to 4 GiB of
memory and a 2 GiB temporary data filesystem. Docker and Podman also cap combined memory and swap;
WSL Containers does not expose a per-container swap limit.
When every framework is tested, the ASP.NET Core shared runtimes for each test target framework are installed
or updated to their latest patch in a per-user folder outside the repository (LocalApplicationData/idunno.Bluesky/test-runtimes),
using Microsoft's dotnet-install script, and DOTNET_ROOT points the tests at them. The SDK version global.json selects
is installed there too and runs the tests, because dotnet test can point test hosts at the directory of the dotnet that
launched them. Runtimes that are no longer installed
machine-wide can therefore still be tested, and nothing is installed machine-wide. On Windows the script's Authenticode
signature must be valid and from Microsoft Corporation. If an update cannot be downloaded, an existing runtime for that
channel is used with a warning.

.PARAMETER Full
Runs the clean (--no-incremental) build with analyzers enabled, and every target framework, instead of the fast local run.

.PARAMETER AllFrameworks
Runs the tests on every target framework. By default the fast local run tests net10.0 only; -Full implies this.
Sets TestAllTargetFrameworks for the build and test runs, so the older framework test builds are test applications.

.PARAMETER ContainerEngine
Selects Docker, WSL Containers (wslc), or Podman. Auto (the default) tries them in that order.
The selected engine must already be running; the script does not install or start engines.
#>
#Requires -Version 7.0
[CmdletBinding()]
param(
    [switch] $Full,
    [switch] $AllFrameworks,
    [ValidateSet('auto', 'docker', 'wslc', 'podman')]
    [string] $ContainerEngine = 'auto'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$suffix = [Guid]::NewGuid().ToString('N')
$logDirectory = Join-Path $PSScriptRoot ".artifacts/test-runs/$suffix"
$containers = [System.Collections.Generic.List[string]]::new()
$runtimeArchitecture = [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString().ToUpperInvariant()
$runtimeLock = $null
$environmentNames = @(
    'TestAllTargetFrameworks',
    'TestTargetFrameworks',
    'IDUNNO_TEST_REQUIRE_EXTERNAL_SERVICES',
    'DOTNET_ROOT',
    "DOTNET_ROOT_$runtimeArchitecture",
    'POSTGRES_PASSWORD',
    'MYSQL_ROOT_PASSWORD',
    'LABELER_TEST_POSTGRESQL_CONNECTION',
    'LABELER_TEST_MYSQL_CONNECTION',
    'BOTSDK_TEST_POSTGRESQL_CONNECTION',
    'BOTSDK_TEST_MYSQL_CONNECTION',
    'REDIS_PASSWORD',
    'AUTH_TEST_REDIS_CONNECTION',
    'AUTH_TEST_REDIS_CLUSTER_CONNECTION'
)
$previousEnvironment = @{}
# The machine-wide dotnet builds; when every framework is tested, the tests run with the private installation instead.
$script:dotnetCommand = 'dotnet'
$total = [Diagnostics.Stopwatch]::StartNew()

function Invoke-DotNet
{
    param([string] $Name, [string[]] $Arguments)

    $logPath = Join-Path $logDirectory "$Name.log"
    Write-Host "Running $Name. Log: $logPath"
    $watch = [Diagnostics.Stopwatch]::StartNew()
    & $script:dotnetCommand @Arguments *> $logPath
    $result = $LASTEXITCODE
    $watch.Stop()
    Get-Content -LiteralPath $logPath -Tail 12 | Out-Host
    "$Name seconds: $($watch.Elapsed.TotalSeconds); exit code: $result" |
        Tee-Object -FilePath (Join-Path $logDirectory 'timing.log') -Append | Out-Host
    if ($result -ne 0)
    {
        throw "$Name failed with exit code $result. Logs: $logDirectory"
    }
}

function Get-LoopbackPort
{
    param([string] $Container, [string] $ContainerPort, [string] $Name)

    if ($engine.Name -eq 'wslc')
    {
        $details = Get-ContainerDetails -Container $Container
        $ports = $details.Ports[$ContainerPort]
        if ($null -ne $ports -and $ports.Count -eq 1 -and $ports[0].HostIp -eq '127.0.0.1' -and $ports[0].HostPort -match '^\d+$')
        {
            return $ports[0].HostPort
        }
    }
    else
    {
        $binding = & $engine.Path port $Container $ContainerPort
        if ($LASTEXITCODE -eq 0 -and $binding -is [string] -and $binding -match '^127\.0\.0\.1:(\d+)$')
        {
            return $Matches[1]
        }
    }
    throw "$Name loopback binding was not found."
}

function Get-ContainerDetails
{
    param([string] $Container)

    $inspection = & $engine.Path container inspect $Container
    if ($LASTEXITCODE -ne 0) { throw "Could not inspect $($engine.Name) container $Container." }
    return ($inspection | ConvertFrom-Json -AsHashtable -NoEnumerate)[0]
}

function Find-ContainerEngine
{
    param([string] $Selection)

    $candidates = if ($Selection -eq 'auto') { 'docker', 'wslc', 'podman' } else { $Selection.ToLowerInvariant() }
    $failures = [System.Collections.Generic.List[string]]::new()
    foreach ($candidate in $candidates)
    {
        $command = Get-Command -Name $candidate -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($null -eq $command)
        {
            $failures.Add("$candidate CLI was not found")
            continue
        }

        [string[]] $infoArguments = switch ($candidate)
        {
            'docker' { 'info', '--format', '{{.OSType}}' }
            'wslc' { 'info' }
            'podman' { 'info', '--format', '{{.Host.OS}}' }
        }
        $info = & $command.Source @infoArguments 2>&1
        if ($LASTEXITCODE -ne 0)
        {
            $failures.Add("$candidate info failed: $($info -join ' ')")
        }
        elseif ($candidate -ne 'wslc' -and $info -cnotcontains 'linux')
        {
            $failures.Add("$candidate did not report a Linux engine")
        }
        else
        {
            return @{ Name = $candidate; Path = $command.Source }
        }
    }
    throw "No usable container engine for -ContainerEngine $Selection. $($failures -join '; ')."
}

# Opens the lock file guarding the private runtime folder. Concurrent runs (for example from other worktrees) share
# a read lock while testing; an install takes it exclusively, so a runtime is never updated while another run uses it.
function Open-RuntimeLock
{
    param([string] $Path, [switch] $Exclusive)

    $access = if ($Exclusive) { [IO.FileAccess]::ReadWrite } else { [IO.FileAccess]::Read }
    $share = if ($Exclusive) { [IO.FileShare]::None } else { [IO.FileShare]::Read }
    $deadline = [DateTimeOffset]::UtcNow.AddMinutes(30)
    $announced = $false
    while ($true)
    {
        try
        {
            return [IO.File]::Open($Path, [IO.FileMode]::OpenOrCreate, $access, $share)
        }
        catch [IO.IOException]
        {
            if ([DateTimeOffset]::UtcNow -ge $deadline) { throw "Timed out waiting for the test runtime lock $Path." }
            if (!$announced)
            {
                Write-Host "Waiting for another test run to release $Path."
                $announced = $true
            }
            Start-Sleep -Seconds 2
        }
    }
}

# Installs, or updates to the latest patch, the ASP.NET Core shared runtime (which includes the base runtime) for each
# test target framework into a per-user folder, so frameworks that are not installed machine-wide can still be tested.
# The SDK that global.json selects is installed there too, so the tests can be run with that folder's dotnet: dotnet test
# can point test hosts at the directory of the dotnet that launched them, overriding DOTNET_ROOT.
# Returns a read lock on the folder that must be held while tests use it.
function Install-TestRuntimes
{
    param([string] $InstallDirectory)

    [xml] $testProps = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'test/Directory.Build.props') -Raw
    $channels = @($testProps.SelectNodes('//TargetFrameworks') | ForEach-Object { $_.InnerText -split ';' } |
        ForEach-Object { if ($_.Trim() -match '^net(\d+\.\d+)$') { $Matches[1] } } | Sort-Object -Unique)
    if ($channels.Count -eq 0) { throw 'No test target frameworks were found in test/Directory.Build.props.' }
    $sdkVersion = (& dotnet --version).Trim()
    if ($LASTEXITCODE -ne 0 -or $sdkVersion -notmatch '^\d+\.\d+\.\d+') { throw "Could not determine the SDK version: $sdkVersion" }
    $installs = @($channels | ForEach-Object {
            @{ Name = ".NET $_ runtime"; Log = "runtime-$_"; Existing = "shared/Microsoft.AspNetCore.App/$_.*"
                Arguments = @{ Runtime = 'aspnetcore'; Channel = $_ }; ShArguments = @('--runtime', 'aspnetcore', '--channel', $_) }
        })
    $installs += @{ Name = ".NET SDK $sdkVersion"; Log = "sdk-$sdkVersion"; Existing = "sdk/$sdkVersion"
        Arguments = @{ Version = $sdkVersion }; ShArguments = @('--version', $sdkVersion) }

    New-Item -ItemType Directory -Force -Path $InstallDirectory | Out-Null
    $lockPath = Join-Path $InstallDirectory '.lock'
    $lock = Open-RuntimeLock -Path $lockPath -Exclusive
    try
    {
        $scriptName = if ($IsWindows) { 'dotnet-install.ps1' } else { 'dotnet-install.sh' }
        $installScript = Join-Path $logDirectory $scriptName
        $scriptAvailable = $true
        try
        {
            Invoke-WebRequest -Uri "https://dot.net/v1/$scriptName" -OutFile $installScript
        }
        catch
        {
            $scriptAvailable = $false
            Write-Warning "Could not download ${scriptName}: $_"
        }
        if ($scriptAvailable -and $IsWindows)
        {
            $signature = Get-AuthenticodeSignature -FilePath $installScript
            $expectedSigner = 'CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US'
            if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -ne $expectedSigner)
            {
                throw "$scriptName signature was not valid and from Microsoft Corporation: $($signature.Status) $($signature.SignerCertificate.Subject)"
            }
        }

        foreach ($install in $installs)
        {
            $installLog = Join-Path $logDirectory "$($install.Log).log"
            $installed = $false
            if ($scriptAvailable)
            {
                try
                {
                    if ($IsWindows)
                    {
                        $arguments = $install.Arguments
                        & $installScript @arguments -InstallDir $InstallDirectory -NoPath *> $installLog
                        $installed = $true
                    }
                    else
                    {
                        & bash $installScript @($install.ShArguments) --install-dir $InstallDirectory --no-path *> $installLog
                        $installed = $LASTEXITCODE -eq 0
                    }
                }
                catch
                {
                    "$_" | Add-Content -LiteralPath $installLog
                }
            }
            if (!$installed)
            {
                if (!(Test-Path -Path (Join-Path $InstallDirectory $install.Existing))) { throw "The $($install.Name) could not be installed. Log: $installLog" }
                Write-Warning "The $($install.Name) could not be updated; using the existing installation. Log: $installLog"
            }
        }
    }
    finally
    {
        $lock.Dispose()
    }

    $readLock = Open-RuntimeLock -Path $lockPath
    foreach ($framework in 'Microsoft.NETCore.App', 'Microsoft.AspNetCore.App')
    {
        $versions = (Get-ChildItem -Directory -Path (Join-Path $InstallDirectory "shared/$framework")).Name -join ', '
        "Test runtimes ${framework}: $versions" | Tee-Object -FilePath (Join-Path $logDirectory 'timing.log') -Append | Out-Host
    }
    "Test SDK: $sdkVersion" | Tee-Object -FilePath (Join-Path $logDirectory 'timing.log') -Append | Out-Host
    return $readLock
}

# Authenticates and pings over the published port, so the check is made from the test runner rather than inside the container.
function Test-RedisConnection
{
    param([string] $Port, [string] $Password)

    try
    {
        $client = [Net.Sockets.TcpClient]::new('127.0.0.1', [int] $Port)
        try
        {
            $stream = $client.GetStream()
            $stream.ReadTimeout = 5000
            $request = [Text.Encoding]::ASCII.GetBytes("AUTH $Password`r`nPING`r`n")
            $stream.Write($request, 0, $request.Length)
            $reader = [IO.StreamReader]::new($stream, [Text.Encoding]::ASCII)
            return ($reader.ReadLine() -eq '+OK') -and ($reader.ReadLine() -eq '+PONG')
        }
        finally
        {
            $client.Dispose()
        }
    }
    catch
    {
        return $false
    }
}

Push-Location $PSScriptRoot
try
{
    New-Item -ItemType Directory -Path $logDirectory | Out-Null
    foreach ($name in $environmentNames)
    {
        $previousEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
    }
    $engine = Find-ContainerEngine -Selection $ContainerEngine
    "Container engine: $($engine.Name)" | Tee-Object -FilePath (Join-Path $logDirectory 'timing.log') | Out-Host
    $databaseLimits = @('--memory=4g')
    $redisLimits = @('--memory=1g')
    if ($engine.Name -ne 'wslc')
    {
        $databaseLimits += '--memory-swap=4g'
        $redisLimits += '--memory-swap=1g'
    }
    # The default is an incremental build without analyzers for fast local iteration. -Full is the clean,
    # analyzer-enabled build that matches CI.
    $buildArguments = @(
        'build', 'idunno.Bluesky.slnx', '-c', 'Debug', '--verbosity', 'quiet',
        '-p:UseSharedCompilation=true', '-maxcpucount', "-bl:$logDirectory\build-{}.binlog")
    if ($Full)
    {
        $buildArguments += '--no-incremental'
    }
    else
    {
        $buildArguments += '-p:RunAnalyzers=false'
    }
    # By default only the net10.0 test builds are test applications (see test/Directory.Build.targets); opt every
    # framework in for both the build and the test runs.
    $env:TestAllTargetFrameworks = if ($Full -or $AllFrameworks) { 'true' } else { $null }
    $env:TestTargetFrameworks = $null
    Invoke-DotNet -Name 'build' -Arguments $buildArguments

    if ($Full -or $AllFrameworks)
    {
        $runtimeDirectory = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'idunno.Bluesky/test-runtimes'
        $runtimeLock = Install-TestRuntimes -InstallDirectory $runtimeDirectory
        # The architecture-specific variable takes precedence, so set both in case either is already set.
        $env:DOTNET_ROOT = $runtimeDirectory
        [Environment]::SetEnvironmentVariable("DOTNET_ROOT_$runtimeArchitecture", $runtimeDirectory, 'Process')
        $script:dotnetCommand = Join-Path $runtimeDirectory ($IsWindows ? 'dotnet.exe' : 'dotnet')
    }

    $password = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    $env:POSTGRES_PASSWORD = $password
    $env:MYSQL_ROOT_PASSWORD = $password
    $postgres = "idunno-tests-$suffix-pg"
    $mysql = "idunno-tests-$suffix-mysql"
    & $engine.Path run --detach --name $postgres --env POSTGRES_PASSWORD --publish '127.0.0.1::5432' `
        @databaseLimits --tmpfs '/var/lib/postgresql/data:rw,size=2147483648' docker.io/library/postgres:17 -c max_connections=500 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Disposable PostgreSQL startup failed.' }
    $containers.Add($postgres)
    & $engine.Path run --detach --name $mysql --env MYSQL_ROOT_PASSWORD --env 'MYSQL_ROOT_HOST=%' `
        --publish '127.0.0.1::3306' @databaseLimits `
        --tmpfs '/var/lib/mysql:rw,size=2147483648' docker.io/library/mysql:8.4 `
        --max-connections=500 --innodb-redo-log-capacity=536870912 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Disposable MySQL startup failed.' }
    $containers.Add($mysql)
    $env:REDIS_PASSWORD = $password
    $redis = "idunno-tests-$suffix-redis"
    $redisCluster = "idunno-tests-$suffix-redis-cluster"
    & $engine.Path run --detach --name $redis --env REDIS_PASSWORD --publish '127.0.0.1::6379' `
        @redisLimits --tmpfs '/data:rw,size=268435456' docker.io/library/redis:7.4 `
        sh -c 'exec redis-server --requirepass "$REDIS_PASSWORD" --appendonly no --save ""' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Disposable Redis startup failed.' }
    $containers.Add($redis)
    # A single node owning every slot still rejects scripts whose keys hash to different slots.
    & $engine.Path run --detach --name $redisCluster --env REDIS_PASSWORD --publish '127.0.0.1::6379' `
        @redisLimits --tmpfs '/data:rw,size=268435456' docker.io/library/redis:7.4 `
        sh -c 'exec redis-server --requirepass "$REDIS_PASSWORD" --cluster-enabled yes --cluster-config-file /data/nodes.conf --appendonly no --save ""' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Disposable Redis cluster startup failed.' }
    $containers.Add($redisCluster)
    $redisPort = Get-LoopbackPort -Container $redis -ContainerPort '6379/tcp' -Name 'Redis'
    $redisClusterPort = Get-LoopbackPort -Container $redisCluster -ContainerPort '6379/tcp' -Name 'Redis cluster'
    $redisClusterConfigured = $false

    $deadline = [DateTimeOffset]::UtcNow.AddMinutes(3)
    do
    {
        & $engine.Path exec $postgres sh -c 'PGPASSWORD="$POSTGRES_PASSWORD" psql -h 127.0.0.1 -U postgres -d postgres -tAc "SELECT 1"' *> $null
        $pgReady = $LASTEXITCODE -eq 0
        & $engine.Path exec $mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql --protocol=TCP -h 127.0.0.1 -uroot -N -e "SELECT 1"' *> $null
        $myReady = $LASTEXITCODE -eq 0
        $redisReady = Test-RedisConnection -Port $redisPort -Password $password
        $redisClusterReady = $false
        if (Test-RedisConnection -Port $redisClusterPort -Password $password)
        {
            if (!$redisClusterConfigured)
            {
                # Clients follow the addresses the cluster announces, so announce the published loopback port.
                & $engine.Path exec $redisCluster sh -c "export REDISCLI_AUTH=`"`$REDIS_PASSWORD`"; redis-cli CONFIG SET cluster-announce-ip 127.0.0.1 && redis-cli CONFIG SET cluster-announce-port $redisClusterPort && redis-cli CLUSTER ADDSLOTSRANGE 0 16383" *> $null
                if ($LASTEXITCODE -ne 0) { throw 'Disposable Redis cluster configuration failed.' }
                $redisClusterConfigured = $true
            }
            $clusterInfo = & $engine.Path exec $redisCluster sh -c 'REDISCLI_AUTH="$REDIS_PASSWORD" redis-cli CLUSTER INFO'
            $redisClusterReady = $LASTEXITCODE -eq 0 -and ($clusterInfo -match '^cluster_state:ok')
        }
        if ($pgReady -and $myReady -and $redisReady -and $redisClusterReady) { break }
        Start-Sleep -Seconds 1
    } while ([DateTimeOffset]::UtcNow -lt $deadline)
    if (!$pgReady -or !$myReady -or !$redisReady -or !$redisClusterReady) { throw 'Disposable databases did not become ready for authenticated TCP access.' }

    $pgPort = Get-LoopbackPort -Container $postgres -ContainerPort '5432/tcp' -Name 'PostgreSQL'
    $myPort = Get-LoopbackPort -Container $mysql -ContainerPort '3306/tcp' -Name 'MySQL'
    $env:LABELER_TEST_POSTGRESQL_CONNECTION = "Host=127.0.0.1;Port=$pgPort;Username=postgres;Password=$password;Database=postgres;SSL Mode=Disable"
    $env:LABELER_TEST_MYSQL_CONNECTION = "Server=127.0.0.1;Port=$myPort;User ID=root;Password=$password;SslMode=None;AllowPublicKeyRetrieval=True"
    $env:BOTSDK_TEST_POSTGRESQL_CONNECTION = $env:LABELER_TEST_POSTGRESQL_CONNECTION
    $env:BOTSDK_TEST_MYSQL_CONNECTION = $env:LABELER_TEST_MYSQL_CONNECTION
    $env:AUTH_TEST_REDIS_CONNECTION = "127.0.0.1:$redisPort,password=$password"
    $env:AUTH_TEST_REDIS_CLUSTER_CONNECTION = "127.0.0.1:$redisClusterPort,password=$password"
    $env:IDUNNO_TEST_REQUIRE_EXTERNAL_SERVICES = 'true'
    $frameworkArguments = @()
    if (-not ($Full -or $AllFrameworks))
    {
        $frameworkArguments = @('--framework', 'net10.0')
    }
    foreach ($provider in @('PostgreSql', 'MySql'))
    {
        Invoke-DotNet -Name "database-preflight-$provider" -Arguments (@(
            'test', '--project', 'test/idunno.Bluesky.Labeler.Test/idunno.Bluesky.Labeler.Test.csproj',
            '--no-build', '--no-restore', '--filter-method',
            "*.ProviderConformance${provider}Tests.RefusesRotationWithoutARegisteredHost",
            "-bl:$logDirectory\database-preflight-$provider-{}.binlog") + $frameworkArguments)
    }

    # The database passes run one test application at a time and exclude the Redis tests, which run last on their own;
    # on a shared machine, starting every test application at once can delay Redis replies past the client's timeout.
    $solution = Join-Path $PSScriptRoot 'idunno.Bluesky.slnx'
    $redisTestProject = 'test/idunno.Bluesky.AspNet.Authentication.Redis.Test/idunno.Bluesky.AspNet.Authentication.Redis.Test.csproj'
    $solutionProjects = @(([xml](Get-Content -LiteralPath $solution -Raw)).SelectNodes('//Project') | ForEach-Object { $_.Path })
    $databaseProjects = @($solutionProjects | Where-Object { $_ -ne $redisTestProject })
    if ($databaseProjects.Count -ne $solutionProjects.Count - 1)
    {
        throw "Could not exclude $redisTestProject from $solution."
    }
    $databaseSolutionFilter = Join-Path $logDirectory 'database-tests.slnf'
    @{ solution = @{ path = $solution; projects = $databaseProjects } } |
        ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $databaseSolutionFilter -Encoding utf8NoBOM
    $sequentialArguments = @('--solution', $databaseSolutionFilter, '--max-parallel-test-modules', '1')

    $mysqlConnection = $env:LABELER_TEST_MYSQL_CONNECTION
    $env:LABELER_TEST_MYSQL_CONNECTION = $null
    $env:BOTSDK_TEST_MYSQL_CONNECTION = $null
    Invoke-DotNet -Name 'tests-postgresql' -Arguments (@(
        'test') + $sequentialArguments + @('--no-build', '--no-restore', '--results-directory', "$logDirectory\results\postgresql",
        '--report-xunit-junit', '--filter-not-display-name', '*mysql*',
        "-bl:$logDirectory\tests-postgresql-{}.binlog") + $frameworkArguments)
    if (Select-String -Path (Join-Path $logDirectory 'tests-postgresql.log') -Quiet `
        -Pattern '^\s*Set ((BOTSDK|LABELER)_TEST_(MYSQL|POSTGRESQL)|AUTH_TEST_REDIS(_CLUSTER)?)_CONNECTION\b')
    {
        throw "A database test was skipped because its connection was missing. Logs: $logDirectory"
    }

    $env:LABELER_TEST_POSTGRESQL_CONNECTION = $null
    $env:BOTSDK_TEST_POSTGRESQL_CONNECTION = $null
    $env:LABELER_TEST_MYSQL_CONNECTION = $mysqlConnection
    $env:BOTSDK_TEST_MYSQL_CONNECTION = $mysqlConnection
    # Modules without MySQL-named tests return exit code 8; require at least one test overall.
    Invoke-DotNet -Name 'tests-mysql' -Arguments (@(
        'test') + $sequentialArguments + @('--no-build', '--no-restore', '--results-directory', "$logDirectory\results\mysql",
        '--report-xunit-junit', '--filter-display-name', '*mysql*', '--ignore-exit-code', '8',
        '--minimum-expected-tests', '1', "-bl:$logDirectory\tests-mysql-{}.binlog") + $frameworkArguments)
    if (Select-String -Path (Join-Path $logDirectory 'tests-mysql.log') -Quiet `
        -Pattern '^\s*Set ((BOTSDK|LABELER)_TEST_(MYSQL|POSTGRESQL)|AUTH_TEST_REDIS(_CLUSTER)?)_CONNECTION\b')
    {
        throw "A database test was skipped because its connection was missing. Logs: $logDirectory"
    }

    Invoke-DotNet -Name 'tests-redis' -Arguments (@(
        'test', '--project', $redisTestProject, '--no-build', '--no-restore',
        '--results-directory', "$logDirectory\results\redis", '--report-xunit-junit',
        "-bl:$logDirectory\tests-redis-{}.binlog") + $frameworkArguments)
    if (Select-String -Path (Join-Path $logDirectory 'tests-redis.log') -Quiet `
        -Pattern '^\s*Set AUTH_TEST_REDIS(_CLUSTER)?_CONNECTION\b')
    {
        throw "A Redis test was skipped because its connection was missing. Logs: $logDirectory"
    }
}
finally
{
    $cleanupFailed = $false
    foreach ($container in $containers)
    {
        $resourceLog = Join-Path $logDirectory "$container-resources.log"
        if ($engine.Name -ne 'docker')
        {
            try
            {
                $details = Get-ContainerDetails -Container $container
                # The full inspect payload contains database passwords; persist only resource diagnostics.
                @{
                    Name = $details.Name
                    Memory = $details.HostConfig.Memory
                    MemorySwap = $details.HostConfig['MemorySwap']
                    NanoCpus = $details.HostConfig['NanoCpus']
                    Tmpfs = $details.HostConfig['Tmpfs']
                    Mounts = $details.Mounts
                    OomKilled = $details.State['OOMKilled']
                    ExitCode = $details.State.ExitCode
                } | ConvertTo-Json -Depth 8 > $resourceLog
            }
            catch
            {
                Write-Warning "Could not capture resource diagnostics for ${container}: $_"
            }
        }
        else
        {
            & $engine.Path inspect --format '{{.Name}} memory={{.HostConfig.Memory}} memorySwap={{.HostConfig.MemorySwap}} nanoCpus={{.HostConfig.NanoCpus}} tmpfs={{json .HostConfig.Tmpfs}} oomKilled={{.State.OOMKilled}} exitCode={{.State.ExitCode}}' `
                $container *> $resourceLog
            if ($LASTEXITCODE -ne 0) { Write-Warning "Could not capture resource diagnostics for $container." }
        }
        & $engine.Path logs $container *> (Join-Path $logDirectory "$container.log")
        if ($LASTEXITCODE -ne 0) { Write-Warning "Could not capture logs for $container." }
        & $engine.Path rm --force --volumes $container | Out-Null
        if ($LASTEXITCODE -ne 0)
        {
            $cleanupFailed = $true
            Write-Warning "Cleanup failed for $container. Remove this run-owned container explicitly."
        }
    }
    foreach ($name in $previousEnvironment.Keys)
    {
        [Environment]::SetEnvironmentVariable($name, $previousEnvironment[$name], 'Process')
    }
    if ($null -ne $runtimeLock) { $runtimeLock.Dispose() }
    $total.Stop()
    "Total build/setup/tests/cleanup: $($total.Elapsed)" |
        Tee-Object -FilePath (Join-Path $logDirectory 'timing.log') -Append | Out-Host
    Pop-Location
    if ($cleanupFailed) { throw "Disposable database cleanup failed. Logs: $logDirectory" }
}
