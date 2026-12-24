param(
    [Parameter(Mandatory)][string]$Brief,
    [Parameter(Mandatory)][string]$RunDirectory,
    [Parameter(Mandatory)][string]$McpPath,
    [string]$DshRuntimeDirectory = '',
    [ValidateSet('workspace-write', 'danger-full-access', 'read-only')][string]$PermissionMode = 'workspace-write',
    [string[]]$AddDir = @()
)
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($DshRuntimeDirectory)) {
    $DshRuntimeDirectory = Join-Path $PSScriptRoot '../artifacts/dsh-runtime-0.2.2-rc.5'
}
$briefPath = (Resolve-Path -LiteralPath $Brief).Path
$server = (Resolve-Path -LiteralPath $McpPath).Path
$runtime = (Resolve-Path -LiteralPath $DshRuntimeDirectory).Path
$dshEntry = Join-Path $runtime 'node_modules/@deepseek-ai/dsh/lib/bin.js'
if (!(Test-Path -LiteralPath $dshEntry -PathType Leaf)) { throw "DSH CLI is missing: $dshEntry" }
$dshVersion = (node $dshEntry --version | Select-Object -Last 1)
if ($LASTEXITCODE -ne 0 -or $dshVersion -notmatch '^\d+\.\d+\.\d+') { throw 'Could not identify the selected DSH CLI.' }
$versionNumber = [version]($dshVersion -split '-', 2)[0]
if ($versionNumber -lt [version]'0.2.2') { throw 'This launcher requires the built-in Agent Teams from DSH 0.2.2 or newer.' }
$dshHomeBefore = $env:DSH_HOME
$credentialHome = if ($dshHomeBefore) { $dshHomeBefore } else { Join-Path ([Environment]::GetFolderPath('UserProfile')) '.dsh' }
$credentialPath = Join-Path $credentialHome '.credentials.yaml'
$isolatedDshHome = Join-Path $runtime 'team-home'
$null = New-Item -ItemType Directory -Path $isolatedDshHome -Force
$skills = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../skills')).Path
$goProvider = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'opencode-go.dsh.patch.yml')).Path
$null = New-Item -ItemType Directory -Path $RunDirectory -Force
$run = (Resolve-Path -LiteralPath $RunDirectory).Path
$stdout = Join-Path $run 'dsh-events.jsonl'
$stderr = Join-Path $run 'dsh-errors.log'
$timing = Join-Path $run 'dsh-timing.json'
$patch = Join-Path $run 'dsh-compositor.patch.yml'
foreach ($path in @($stdout, $stderr, $timing, $patch)) {
    if (Test-Path -LiteralPath $path) { throw "Choose a new run directory. Already exists: $path" }
}
$serverYaml = ConvertTo-Json -InputObject $server -Compress
$credentialPathYaml = ConvertTo-Json -InputObject $credentialPath -Compress
$skillsYaml = ConvertTo-Json -InputObject $skills -Compress
@"
- insert:
    - id: compositor-team-mcp
      name: '@deepseek-ai/dsh-mcp-client'
      config:
        serverName: compositor
        transport: stdio
        command: $serverYaml
        toolCallTimeoutMs: 180000
- id: skill-filesystem
  config:
    customSkillDirs: [$skillsYaml]
- id: agent-team
  config:
    defaultEnabled: true
- id: credentials
  disabled: false
  config:
    path: $credentialPathYaml
"@ | Set-Content -LiteralPath $patch -Encoding utf8

$began = [DateTimeOffset]::UtcNow
$watch = [Diagnostics.Stopwatch]::StartNew()
$status = 1
# Keep one routing session for the lifetime of this production.
$previousGoSession = $env:COMPOSITOR_GO_SESSION_ID
$env:COMPOSITOR_GO_SESSION_ID = 'ses_' + [Guid]::NewGuid().ToString('N')
$kieKeyBefore = $env:KIE_API_KEY
$kieKeyFile = Join-Path $credentialHome 'kie.key'
if ([string]::IsNullOrWhiteSpace($env:KIE_API_KEY) -and (Test-Path -LiteralPath $kieKeyFile -PathType Leaf)) {
    $env:KIE_API_KEY = (Get-Content -LiteralPath $kieKeyFile -Raw -Encoding utf8).Trim()
}
$env:DSH_HOME = $isolatedDshHome
$pathBefore = $env:PATH
# Skip Microsoft Store AppExecutionAlias pwsh.exe (fails with 0xC0000142 inside restricted child jobs)
$env:PATH = ($env:PATH -split ';' | Where-Object { $_ -and $_ -notmatch 'Microsoft\\WindowsApps' }) -join ';'
Push-Location -LiteralPath $run
$prevErrorPref = $ErrorActionPreference
$prevOutEnc = [Console]::OutputEncoding
$ErrorActionPreference = 'Continue'
try {
    $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
    [Console]::OutputEncoding = $utf8NoBom
    $OutputEncoding = $utf8NoBom
    $dshArgs = @($dshEntry, '--profile', 'headless', '--patch', $patch, '--patch', $goProvider, '--permission-mode', $PermissionMode, '--approval-policy', 'never', '--json')
    foreach ($dir in $AddDir) {
        if (-not [string]::IsNullOrWhiteSpace($dir)) {
            $dshArgs += @('--add-dir', (Resolve-Path -LiteralPath $dir).Path)
        }
    }
    $dshArgs += '-'
    $briefContent = Get-Content -LiteralPath $briefPath -Raw -Encoding utf8
    $briefContent |
        node @dshArgs 2> $stderr |
        Set-Content -LiteralPath $stdout -Encoding utf8
    $status = $LASTEXITCODE
} finally {
    [Console]::OutputEncoding = $prevOutEnc
    $ErrorActionPreference = $prevErrorPref
    Pop-Location
    $env:COMPOSITOR_GO_SESSION_ID = $previousGoSession
    $env:DSH_HOME = $dshHomeBefore
    $env:PATH = $pathBefore
    $env:KIE_API_KEY = $kieKeyBefore
    [ordered]@{
        dshVersion = $dshVersion
        provider = 'opencode-go'
        model = 'deepseek-v4.1-flash'
        startedAt = $began.ToString('o')
        endedAt = [DateTimeOffset]::UtcNow.ToString('o')
        elapsedSeconds = $watch.Elapsed.TotalSeconds
        exitCode = $status
    } | ConvertTo-Json | Set-Content -LiteralPath $timing -Encoding utf8
}
exit $status
