<#
.SYNOPSIS
Starts a local Jetstream for Spaces test harness and prints the endpoints, broker token and test accounts needed to use it.

.DESCRIPTION
Builds and starts, with Docker Compose, a disposable Spaces test network:

* devnet: the atproto dev-env PLC directory and a Spaces-capable reference PDS, with two test accounts, alice.test and
  bob.test, created with random passwords.
* sidecar: Bluesky's jetstream-spaces service, built from its repository at a pinned commit, in its loopback development mode.
* pubjet: a stand-in for public Jetstream that accepts the sidecar's account-event subscription and sends nothing.
* notify-tls: Caddy, serving the sidecar's notification listener as https://sidecar.localhost, because jetstream-spaces
  requires an HTTPS notification origin. The PDS trusts the generated certificate; nothing else does.

The PLC directory, PDS and sidecar are published on the host loopback address only. Point an AtProtoAgent at the PDS, with
AtProtoAgentOptions.PlcDirectoryServer set to the PLC directory, and an IHttpClientFactory that allows loopback connections,
because the default SSRF protection refuses them. The sidecar's /app control WebSocket and its event stream use the broker
token as a bearer token. Only one /app connection is accepted at a time.

The script writes the result object, including the broker token and account passwords, to the success pipeline. Generated
state (the TLS certificate and key, broker token, and a snapshot of the working tree for -RunScenario) is kept under the
ignored .artifacts/test-runs/spaces-jetstream directory. The network's data is held in containers and volumes only, and is
lost when the harness is removed.

Requires PowerShell 7, Docker with Compose v2 and a Linux engine, and network access to fetch the pinned atproto and
jetstream-spaces sources. The first build takes several minutes.

.PARAMETER RunScenario
Also builds and runs the end-to-end scenario client in .artifacts/spaces-jetstream/scenario, against a snapshot of the
current working tree, including uncommitted changes. It creates a space, writes records before and after the sidecar
starts syncing, and checks that backfill, live create and live delete events arrive. Its log is saved in the state
directory, and the script fails if the scenario fails. The scenario holds the sidecar's single /app connection while it runs.

.PARAMETER Remove
Stops and removes the harness containers and volumes, then exits. Generated state is left in place.

.PARAMETER ProjectName
The Docker Compose project name. Defaults to idunno-spaces-jetstream.

.PARAMETER PlcPort
The loopback port for the PLC directory. Defaults to 2582. The same port is used inside the harness.

.PARAMETER PdsPort
The loopback port for the PDS. Defaults to 2583. The same port is used inside the harness and appears in the accounts' DID
documents.

.PARAMETER SidecarPort
The loopback port for the sidecar's /app control WebSocket, event stream and status endpoint. Defaults to 3002.

.PARAMETER JetstreamSpacesCommit
The jetstream-spaces commit to build. Defaults to a commit this harness was tested with.

.PARAMETER StateDirectory
Where generated state is kept. Defaults to .artifacts/test-runs/spaces-jetstream.

.EXAMPLE
$harness = .\Start-SpacesJetstreamHarness.ps1

.EXAMPLE
.\Start-SpacesJetstreamHarness.ps1 -RunScenario

.EXAMPLE
.\Start-SpacesJetstreamHarness.ps1 -Remove
#>
#Requires -Version 7.0
[CmdletBinding(DefaultParameterSetName = 'Start')]
param(
    [Parameter(ParameterSetName = 'Start')]
    [switch] $RunScenario,

    [Parameter(Mandatory, ParameterSetName = 'Remove')]
    [switch] $Remove,

    [Parameter()]
    [ValidatePattern('^[a-z0-9][a-z0-9_-]*$')]
    [string] $ProjectName = 'idunno-spaces-jetstream',

    [Parameter(ParameterSetName = 'Start')]
    [ValidateRange(1, 65535)]
    [int] $PlcPort = 2582,

    [Parameter(ParameterSetName = 'Start')]
    [ValidateRange(1, 65535)]
    [int] $PdsPort = 2583,

    [Parameter(ParameterSetName = 'Start')]
    [ValidateRange(1, 65535)]
    [int] $SidecarPort = 3002,

    [Parameter(ParameterSetName = 'Start')]
    [ValidatePattern('^[0-9a-f]{40}$')]
    [string] $JetstreamSpacesCommit = '7916fc1dad4476a09818550f9e52c7899ec26946',

    [Parameter()]
    [ValidateNotNullOrEmpty()]
    [string] $StateDirectory = (Join-Path $PSScriptRoot 'test-runs\spaces-jetstream')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

$composeFile = Join-Path $PSScriptRoot 'spaces-jetstream\compose.yaml'
$repositoryRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$environmentNames = @('HARNESS_STATE', 'PLC_PORT', 'PDS_PORT', 'SIDECAR_PORT', 'JETSTREAM_SPACES_COMMIT')

$script:DockerPath =
    Get-Command -Name 'docker' -CommandType Application -ErrorAction SilentlyContinue |
    Select-Object -First 1 -ExpandProperty Source

function Invoke-Compose
{
    param(
        [Parameter(Mandatory)]
        [string[]] $Arguments,

        [Parameter(Mandatory)]
        [string] $FailureMessage
    )

    $output = & $script:DockerPath compose --project-name $ProjectName --file $composeFile @Arguments 2>&1
    if ($LASTEXITCODE -ne 0)
    {
        $output | Out-Host
        throw "$FailureMessage Docker Compose exited with code $LASTEXITCODE."
    }

    return $output
}

# A self-signed CA certificate for sidecar.localhost, used by Caddy and trusted by the PDS only.
function New-HarnessCertificate
{
    param([Parameter(Mandatory)] [string] $Directory)

    $key = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
    try
    {
        $request = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new(
            'CN=sidecar.localhost',
            $key,
            [System.Security.Cryptography.HashAlgorithmName]::SHA256)
        $names = [System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
        $names.AddDnsName('sidecar.localhost')
        $request.CertificateExtensions.Add($names.Build())
        $request.CertificateExtensions.Add(
            [System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($true, $false, 0, $true))
        $now = [DateTimeOffset]::UtcNow
        $certificate = $request.CreateSelfSigned($now.AddMinutes(-5), $now.AddDays(30))
        try
        {
            Set-Content -LiteralPath (Join-Path $Directory 'cert.pem') -Value $certificate.ExportCertificatePem() -NoNewline
            Set-Content -LiteralPath (Join-Path $Directory 'key.pem') -Value $key.ExportPkcs8PrivateKeyPem() -NoNewline
        }
        finally
        {
            $certificate.Dispose()
        }
    }
    finally
    {
        $key.Dispose()
    }
}

# Copies tracked and untracked, non-ignored files, so the scenario builds against uncommitted changes.
function Copy-WorkingTree
{
    param([Parameter(Mandatory)] [string] $Destination)

    if (Test-Path -LiteralPath $Destination)
    {
        Remove-Item -LiteralPath $Destination -Recurse -Force
    }

    $files = & git -C $repositoryRoot ls-files -z --cached --others --exclude-standard
    if ($LASTEXITCODE -ne 0)
    {
        throw 'The working tree could not be listed with git.'
    }

    foreach ($relativePath in ($files -join '').Split([char] 0, [StringSplitOptions]::RemoveEmptyEntries))
    {
        $source = Join-Path $repositoryRoot $relativePath
        if (-not (Test-Path -LiteralPath $source -PathType Leaf))
        {
            continue
        }

        $target = Join-Path $Destination $relativePath
        $parent = Split-Path -Parent $target
        if (-not (Test-Path -LiteralPath $parent))
        {
            New-Item -ItemType Directory -Path $parent | Out-Null
        }

        Copy-Item -LiteralPath $source -Destination $target
    }
}

if ($null -eq $script:DockerPath)
{
    throw 'Docker is required and must be available on PATH.'
}

$osType = & $script:DockerPath info --format '{{.OSType}}' 2>&1
if ($LASTEXITCODE -ne 0 -or "$osType".Trim() -ne 'linux')
{
    throw 'Docker is installed but is not responding with a Linux engine. Start Docker Desktop and try again.'
}

& $script:DockerPath compose version 2>&1 | Out-Null
if ($LASTEXITCODE -ne 0)
{
    throw 'Docker Compose v2 is required.'
}

$previousEnvironment = @{}
foreach ($name in $environmentNames)
{
    $previousEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}

try
{
    New-Item -ItemType Directory -Force -Path $StateDirectory | Out-Null
    $StateDirectory = (Resolve-Path -LiteralPath $StateDirectory).Path

    # Compose interpolates these into compose.yaml.
    $env:HARNESS_STATE = $StateDirectory
    $env:PLC_PORT = "$PlcPort"
    $env:PDS_PORT = "$PdsPort"
    $env:SIDECAR_PORT = "$SidecarPort"
    $env:JETSTREAM_SPACES_COMMIT = $JetstreamSpacesCommit

    if ($Remove)
    {
        Invoke-Compose -Arguments @('--profile', 'scenario', 'down', '--volumes', '--remove-orphans') `
            -FailureMessage 'The harness could not be removed.' | Out-Null
        Write-Verbose "Removed the '$ProjectName' harness. Generated state remains in '$StateDirectory'."
        return
    }

    $existing = Invoke-Compose -Arguments @('ps', '--all', '--quiet') -FailureMessage 'Existing harness containers could not be listed.'
    if (-not [string]::IsNullOrWhiteSpace(($existing -join '')))
    {
        throw "The '$ProjectName' harness already exists. Run this script with -Remove before starting it again."
    }

    $certificates = Join-Path $StateDirectory 'certs'
    New-Item -ItemType Directory -Force -Path $certificates | Out-Null
    New-HarnessCertificate -Directory $certificates

    $brokerToken = [Convert]::ToHexString([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32)).ToLowerInvariant()
    Set-Content -LiteralPath (Join-Path $StateDirectory 'broker-token') -Value $brokerToken -NoNewline

    Write-Verbose 'Building and starting the harness. The first build fetches and compiles atproto and jetstream-spaces.'
    Invoke-Compose -Arguments @('up', '--detach', '--build', '--wait', '--wait-timeout', '600') `
        -FailureMessage "The '$ProjectName' harness could not be started. Check 'docker compose --project-name $ProjectName logs'." |
        ForEach-Object { Write-Verbose "$_" }

    $accountsJson = Invoke-Compose -Arguments @('exec', '-T', 'devnet', 'cat', '/shared/accounts.json') `
        -FailureMessage 'The test accounts could not be read.'
    $accounts = ($accountsJson -join '') | ConvertFrom-Json

    $scenarioLog = $null
    if ($RunScenario)
    {
        Copy-WorkingTree -Destination (Join-Path $StateDirectory 'repo')
        $scenarioLog = Join-Path $StateDirectory 'scenario.log'
        Write-Verbose "Building and running the scenario. Log: $scenarioLog"
        & $script:DockerPath compose --project-name $ProjectName --file $composeFile --profile scenario `
            run --build --rm --no-deps scenario *> $scenarioLog
        $scenarioExitCode = $LASTEXITCODE
        Get-Content -LiteralPath $scenarioLog -Tail 15 | ForEach-Object { Write-Verbose $_ }
        if ($scenarioExitCode -ne 0 -or -not (Select-String -LiteralPath $scenarioLog -Pattern '\[result\] PASS' -Quiet))
        {
            throw "The scenario failed with exit code $scenarioExitCode. Log: $scenarioLog"
        }
    }

    [pscustomobject]@{
        PdsUri = [Uri] "http://localhost:$PdsPort"
        PlcDirectoryUri = [Uri] "http://localhost:$PlcPort"
        SidecarControlUri = [Uri] "ws://localhost:$SidecarPort/app"
        SidecarEventsUri = [Uri] "ws://localhost:$SidecarPort/xrpc/network.bsky.jetstream.spaces.subscribeEvents"
        SidecarStatusUri = [Uri] "http://localhost:$SidecarPort/xrpc/network.bsky.jetstream.spaces.getStatus"
        BrokerToken = $brokerToken
        Accounts = @(
            foreach ($name in 'alice', 'bob')
            {
                [pscustomobject]@{
                    Handle = $accounts.$name.handle
                    Did = $accounts.$name.did
                    Password = $accounts.$name.password
                }
            })
        ScenarioLog = $scenarioLog
        ProjectName = $ProjectName
    }
}
finally
{
    foreach ($name in $previousEnvironment.Keys)
    {
        [Environment]::SetEnvironmentVariable($name, $previousEnvironment[$name], 'Process')
    }
}
