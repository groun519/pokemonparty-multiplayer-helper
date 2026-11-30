param(
    [ValidateSet('Build', 'Check', 'Publish')][string]$Task = 'Check',
    [string]$DotnetPath,
    [string]$GameFolder,
    [string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$partyRoot = $PSScriptRoot
if (!$DotnetPath) {
    $partyLocalSdk = Join-Path $partyRoot '.tools/dotnet/dotnet.exe'
    $DotnetPath = if (Test-Path -LiteralPath $partyLocalSdk) { $partyLocalSdk } else { (Get-Command dotnet -ErrorAction Stop).Source }
}
$DotnetPath = [IO.Path]::GetFullPath($DotnetPath)
$partySdkRoot = Split-Path -Parent $DotnetPath
$partyEnvironment = @{}
foreach ($partyName in @('MSBuildSDKsPath', 'DOTNET_ROOT', 'DOTNET_CLI_TELEMETRY_OPTOUT', 'DOTNET_SKIP_FIRST_TIME_EXPERIENCE')) {
    $partyEnvironment[$partyName] = [Environment]::GetEnvironmentVariable($partyName)
}
Push-Location $partyRoot
try {
    $env:DOTNET_ROOT = $partySdkRoot
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $partySdkVersion = (& $DotnetPath --version).Trim()
    if ($LASTEXITCODE -ne 0 -or !$partySdkVersion.StartsWith('10.')) { throw '.NET 10 SDK is required.' }
    $env:MSBuildSDKsPath = Join-Path $partySdkRoot "sdk/$partySdkVersion/Sdks"
    $partyEvidence = Join-Path $partyRoot 'artifacts/checks'
    New-Item -ItemType Directory -Path $partyEvidence -Force | Out-Null
    & $DotnetPath build src/PartyHelper.App/PartyHelper.App.csproj -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Application build failed.' }
    if ($Task -eq 'Build') { return }
    & $DotnetPath build checks/PartyHelper.Checks/PartyHelper.Checks.csproj -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Check harness build failed.' }
    $partyChecks = Join-Path $partyRoot 'checks/PartyHelper.Checks/bin/Release/net10.0-windows/PartyHelper.Checks.dll'
    & $DotnetPath $partyChecks | Tee-Object -FilePath (Join-Path $partyEvidence 'core-checks.json')
    if ($LASTEXITCODE -ne 0) { throw 'Core checks failed.' }
    if ($GameFolder) {
        & $DotnetPath $partyChecks --server-check $GameFolder | Tee-Object -FilePath (Join-Path $partyEvidence 'original-server.txt')
        if ($LASTEXITCODE -ne 0) { throw 'Original server check failed.' }
    }
    $partyApp = Join-Path $partyRoot 'src/PartyHelper.App/bin/Release/net10.0-windows/win-x64/PokemonPartyHelper.dll'
    & $DotnetPath $partyApp --capture-ui (Join-Path $partyRoot 'artifacts/ui')
    if ($LASTEXITCODE -ne 0) { throw 'Native UI checks failed.' }
    if ($Task -eq 'Check') { return }
    $partyVersionNode = ([xml](Get-Content -LiteralPath (Join-Path $partyRoot 'Directory.Build.props') -Raw)).SelectSingleNode('/Project/PropertyGroup/Version')
    if ($null -eq $partyVersionNode) { throw 'Version is missing from Directory.Build.props.' }
    $partyVersion = $partyVersionNode.InnerText
    $partyOutput = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $partyRoot 'artifacts/windows-x64' }
    & $DotnetPath publish src/PartyHelper.App/PartyHelper.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o $partyOutput --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Self-contained publish failed.' }
    Copy-Item -LiteralPath (Join-Path $partyRoot 'README.md') -Destination (Join-Path $partyOutput 'README.md') -Force
    Copy-Item -LiteralPath (Join-Path $partyRoot 'LICENSE') -Destination (Join-Path $partyOutput 'LICENSE') -Force
    Copy-Item -LiteralPath (Join-Path $partyRoot 'CONDITIONS.md') -Destination (Join-Path $partyOutput 'CONDITIONS.md') -Force
    $partyDocs = Join-Path $partyOutput 'docs'
    New-Item -ItemType Directory -Path $partyDocs -Force | Out-Null
    Copy-Item -Path (Join-Path $partyRoot 'docs/*') -Destination $partyDocs -Recurse -Force
    $partyNotices = Join-Path $partyOutput 'third-party'
    New-Item -ItemType Directory -Path $partyNotices -Force | Out-Null
    Copy-Item -Path (Join-Path $partyRoot 'third-party/*') -Destination $partyNotices -Force
    $partyZip = Join-Path $partyRoot "artifacts/party-helper-$partyVersion-windows-x64.zip"
    Compress-Archive -Path (Join-Path $partyOutput 'PokemonPartyHelper.exe'), (Join-Path $partyOutput 'README.md'), (Join-Path $partyOutput 'LICENSE'), (Join-Path $partyOutput 'CONDITIONS.md'), $partyNotices, $partyDocs -DestinationPath $partyZip -Force
    Get-FileHash -LiteralPath (Join-Path $partyOutput 'PokemonPartyHelper.exe'), $partyZip -Algorithm SHA256 | Format-Table -AutoSize
}
finally {
    foreach ($partyName in $partyEnvironment.Keys) { [Environment]::SetEnvironmentVariable($partyName, $partyEnvironment[$partyName], 'Process') }
    Pop-Location
}
