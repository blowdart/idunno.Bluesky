<#
.SYNOPSIS
Runs the clean Debug build and full test suite against disposable databases.

.DESCRIPTION
Requires PowerShell 7 and Docker with Linux containers. Creates unique, loopback-only PostgreSQL 17 and
MySQL 8.4 servers, plus a standalone Redis 7.4 server and a single node Redis 7.4 cluster, with temporary
storage and generated passwords, verifies authenticated access from the test runner, runs every
test project and framework with the default test parallelism, and removes only this run's containers in finally.
Runs PostgreSQL and other tests first, then MySQL-named tests, so the two providers do not compete during the suite.
Logs, the build binary log, JUnit results, and elapsed times are retained under the ignored .artifacts/test-runs directory.
Both database servers permit up to 500 connections to accommodate concurrent test fixtures across frameworks.
The build uses default MSBuild parallelism and shared compilation. By default it is incremental and skips analyzers;
pass -Full for the clean, analyzer-enabled Debug build that matches CI. Each database container is limited to 4 GiB of
memory without additional swap and a 2 GiB temporary data filesystem.

.PARAMETER Full
Runs the clean (--no-incremental) build with analyzers enabled, and every target framework, instead of the fast local run.

.PARAMETER AllFrameworks
Runs the tests on every target framework. By default the fast local run tests net10.0 only; -Full implies this.
#>
#Requires -Version 7.0
[CmdletBinding()]
param(
    [switch] $Full,
    [switch] $AllFrameworks
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$suffix = [Guid]::NewGuid().ToString('N')
$logDirectory = Join-Path $PSScriptRoot ".artifacts/test-runs/$suffix"
$containers = [System.Collections.Generic.List[string]]::new()
$environmentNames = @(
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
$total = [Diagnostics.Stopwatch]::StartNew()

function Invoke-DotNet
{
    param([string] $Name, [string[]] $Arguments)

    $logPath = Join-Path $logDirectory "$Name.log"
    Write-Host "Running $Name. Log: $logPath"
    $watch = [Diagnostics.Stopwatch]::StartNew()
    & dotnet @Arguments *> $logPath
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

    $binding = & docker port $Container $ContainerPort
    if ($LASTEXITCODE -ne 0 -or $binding -notmatch '^127\.0\.0\.1:(\d+)$') { throw "$Name loopback binding was not found." }
    return $Matches[1]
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
    & docker info --format '{{.ServerVersion}}' | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Docker with Linux containers must be running.' }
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
    Invoke-DotNet -Name 'build' -Arguments $buildArguments

    $password = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    $env:POSTGRES_PASSWORD = $password
    $env:MYSQL_ROOT_PASSWORD = $password
    $postgres = "idunno-tests-$suffix-pg"
    $mysql = "idunno-tests-$suffix-mysql"
    & docker run --detach --name $postgres --env POSTGRES_PASSWORD --publish '127.0.0.1::5432' `
        --memory=4g --memory-swap=4g `
        --tmpfs '/var/lib/postgresql/data:rw,size=2147483648' postgres:17 -c max_connections=500 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Disposable PostgreSQL startup failed.' }
    $containers.Add($postgres)
    & docker run --detach --name $mysql --env MYSQL_ROOT_PASSWORD --env 'MYSQL_ROOT_HOST=%' `
        --publish '127.0.0.1::3306' --memory=4g --memory-swap=4g `
        --tmpfs '/var/lib/mysql:rw,size=2147483648' mysql:8.4 `
        --max-connections=500 --innodb-redo-log-capacity=536870912 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Disposable MySQL startup failed.' }
    $containers.Add($mysql)
    $env:REDIS_PASSWORD = $password
    $redis = "idunno-tests-$suffix-redis"
    $redisCluster = "idunno-tests-$suffix-redis-cluster"
    & docker run --detach --name $redis --env REDIS_PASSWORD --publish '127.0.0.1::6379' `
        --memory=1g --memory-swap=1g --tmpfs '/data:rw,size=268435456' redis:7.4 `
        sh -c 'exec redis-server --requirepass "$REDIS_PASSWORD" --appendonly no --save ""' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Disposable Redis startup failed.' }
    $containers.Add($redis)
    # A single node owning every slot still rejects scripts whose keys hash to different slots.
    & docker run --detach --name $redisCluster --env REDIS_PASSWORD --publish '127.0.0.1::6379' `
        --memory=1g --memory-swap=1g --tmpfs '/data:rw,size=268435456' redis:7.4 `
        sh -c 'exec redis-server --requirepass "$REDIS_PASSWORD" --cluster-enabled yes --cluster-config-file /data/nodes.conf --appendonly no --save ""' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Disposable Redis cluster startup failed.' }
    $containers.Add($redisCluster)
    $redisPort = Get-LoopbackPort -Container $redis -ContainerPort '6379/tcp' -Name 'Redis'
    $redisClusterPort = Get-LoopbackPort -Container $redisCluster -ContainerPort '6379/tcp' -Name 'Redis cluster'
    $redisClusterConfigured = $false

    $deadline = [DateTimeOffset]::UtcNow.AddMinutes(3)
    do
    {
        & docker exec $postgres sh -c 'PGPASSWORD="$POSTGRES_PASSWORD" psql -h 127.0.0.1 -U postgres -d postgres -tAc "SELECT 1"' *> $null
        $pgReady = $LASTEXITCODE -eq 0
        & docker exec $mysql sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql --protocol=TCP -h 127.0.0.1 -uroot -N -e "SELECT 1"' *> $null
        $myReady = $LASTEXITCODE -eq 0
        $redisReady = Test-RedisConnection -Port $redisPort -Password $password
        $redisClusterReady = $false
        if (Test-RedisConnection -Port $redisClusterPort -Password $password)
        {
            if (!$redisClusterConfigured)
            {
                # Clients follow the addresses the cluster announces, so announce the published loopback port.
                & docker exec $redisCluster sh -c "export REDISCLI_AUTH=`"`$REDIS_PASSWORD`"; redis-cli CONFIG SET cluster-announce-ip 127.0.0.1 && redis-cli CONFIG SET cluster-announce-port $redisClusterPort && redis-cli CLUSTER ADDSLOTSRANGE 0 16383" *> $null
                if ($LASTEXITCODE -ne 0) { throw 'Disposable Redis cluster configuration failed.' }
                $redisClusterConfigured = $true
            }
            $clusterInfo = & docker exec $redisCluster sh -c 'REDISCLI_AUTH="$REDIS_PASSWORD" redis-cli CLUSTER INFO'
            $redisClusterReady = $LASTEXITCODE -eq 0 -and ($clusterInfo -match '^cluster_state:ok')
        }
        if ($pgReady -and $myReady -and $redisReady -and $redisClusterReady) { break }
        Start-Sleep -Seconds 1
    } while ([DateTimeOffset]::UtcNow -lt $deadline)
    if (!$pgReady -or !$myReady -or !$redisReady -or !$redisClusterReady) { throw 'Disposable databases did not become ready for authenticated TCP access.' }

    $pgBinding = & docker port $postgres 5432/tcp
    if ($LASTEXITCODE -ne 0 -or $pgBinding -notmatch '^127\.0\.0\.1:(\d+)$') { throw 'PostgreSQL loopback binding was not found.' }
    $pgPort = $Matches[1]
    $myBinding = & docker port $mysql 3306/tcp
    if ($LASTEXITCODE -ne 0 -or $myBinding -notmatch '^127\.0\.0\.1:(\d+)$') { throw 'MySQL loopback binding was not found.' }
    $myPort = $Matches[1]
    $env:LABELER_TEST_POSTGRESQL_CONNECTION = "Host=127.0.0.1;Port=$pgPort;Username=postgres;Password=$password;Database=postgres;SSL Mode=Disable"
    $env:LABELER_TEST_MYSQL_CONNECTION = "Server=127.0.0.1;Port=$myPort;User ID=root;Password=$password;SslMode=None;AllowPublicKeyRetrieval=True"
    $env:BOTSDK_TEST_POSTGRESQL_CONNECTION = $env:LABELER_TEST_POSTGRESQL_CONNECTION
    $env:BOTSDK_TEST_MYSQL_CONNECTION = $env:LABELER_TEST_MYSQL_CONNECTION
    $env:AUTH_TEST_REDIS_CONNECTION = "127.0.0.1:$redisPort,password=$password"
    $env:AUTH_TEST_REDIS_CLUSTER_CONNECTION = "127.0.0.1:$redisClusterPort,password=$password"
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

    $mysqlConnection = $env:LABELER_TEST_MYSQL_CONNECTION
    $env:LABELER_TEST_MYSQL_CONNECTION = $null
    $env:BOTSDK_TEST_MYSQL_CONNECTION = $null
    Invoke-DotNet -Name 'tests-postgresql' -Arguments (@(
        'test', '--no-build', '--no-restore', '--results-directory', "$logDirectory\results\postgresql",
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
        'test', '--no-build', '--no-restore', '--results-directory', "$logDirectory\results\mysql",
        '--report-xunit-junit', '--filter-display-name', '*mysql*', '--ignore-exit-code', '8',
        '--minimum-expected-tests', '1', "-bl:$logDirectory\tests-mysql-{}.binlog") + $frameworkArguments)
    if (Select-String -Path (Join-Path $logDirectory 'tests-mysql.log') -Quiet `
        -Pattern '^\s*Set ((BOTSDK|LABELER)_TEST_(MYSQL|POSTGRESQL)|AUTH_TEST_REDIS(_CLUSTER)?)_CONNECTION\b')
    {
        throw "A database test was skipped because its connection was missing. Logs: $logDirectory"
    }
}
finally
{
    $cleanupFailed = $false
    foreach ($container in $containers)
    {
        & docker inspect --format '{{.Name}} memory={{.HostConfig.Memory}} memorySwap={{.HostConfig.MemorySwap}} nanoCpus={{.HostConfig.NanoCpus}} tmpfs={{json .HostConfig.Tmpfs}} oomKilled={{.State.OOMKilled}} exitCode={{.State.ExitCode}}' `
            $container *> (Join-Path $logDirectory "$container-resources.log")
        if ($LASTEXITCODE -ne 0) { Write-Warning "Could not capture resource diagnostics for $container." }
        & docker logs $container *> (Join-Path $logDirectory "$container.log")
        if ($LASTEXITCODE -ne 0) { Write-Warning "Could not capture logs for $container." }
        & docker rm --force --volumes $container | Out-Null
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
    $total.Stop()
    "Total build/setup/tests/cleanup: $($total.Elapsed)" |
        Tee-Object -FilePath (Join-Path $logDirectory 'timing.log') -Append | Out-Host
    Pop-Location
    if ($cleanupFailed) { throw "Disposable database cleanup failed. Logs: $logDirectory" }
}
