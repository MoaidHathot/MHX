#Requires -Version 7.4
[CmdletBinding()]
param([Parameter(Mandatory)] [string] $Executable)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$executablePath = (Resolve-Path -LiteralPath $Executable).Path
$build = ([xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup
$version = [version]$build.Version
$nextVersion = "$($version.Major).$($version.Minor).$($version.Build + 1)"
$extension = if ($IsWindows) { '.exe' } else { '' }
$temporary = Join-Path ([IO.Path]::GetTempPath()) "opencode/mhx-distribution-test-$([Guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $temporary -Force | Out-Null
$utf8 = [Text.UTF8Encoding]::new($false)
$oldProcess = $null
$helper = $null
$saved = @{}
foreach ($name in @('DOTNET_CLI_HOME', 'DOTNET_ADD_GLOBAL_TOOLS_TO_PATH', 'NUGET_PACKAGES', 'NUGET_HTTP_CACHE_PATH', 'DOTNET_CLI_TELEMETRY_OPTOUT', 'DOTNET_NOLOGO', 'MHX_HOME', 'MHX_CONFIG', 'MHX_LAUNCH_DEPTH', 'XDG_CONFIG_HOME')) {
    $saved[$name] = [Environment]::GetEnvironmentVariable($name)
}
try {
    $env:DOTNET_CLI_HOME = Join-Path $temporary 'sdk'
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = '0'
    $env:NUGET_PACKAGES = Join-Path $temporary 'packages'
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $temporary 'http'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    . (Join-Path $root 'scripts/Install-Mhx.ps1') -LibraryOnly
    foreach ($name in @('MHX_HOME', 'MHX_CONFIG', 'MHX_LAUNCH_DEPTH', 'XDG_CONFIG_HOME')) {
        [Environment]::SetEnvironmentVariable($name, [NullString]::Value)
    }
    $fallbackProfiles = Get-MhxProfileDirectory
    $env:XDG_CONFIG_HOME = Join-Path $temporary 'xdg-config'
    $expectedProfiles = Join-Path $env:XDG_CONFIG_HOME 'mhx'
    if ((Get-MhxProfileDirectory) -ne $expectedProfiles) { throw 'Bootstrap does not use XDG_CONFIG_HOME/mhx.' }
    $env:MHX_HOME = Join-Path $temporary 'custom-profiles'
    if ((Get-MhxProfileDirectory) -ne $env:MHX_HOME) { throw 'Bootstrap did not preserve MHX_HOME.' }
    $explicitProfiles = Join-Path $temporary 'explicit-profiles'
    if ((Get-MhxProfileDirectory $explicitProfiles) -ne $explicitProfiles) { throw 'Explicit profile directory lost precedence.' }
    $env:MHX_HOME = 'invalid-relative'
    if ((Get-MhxProfileDirectory $explicitProfiles) -ne $explicitProfiles) { throw 'Explicit profile directory must not depend on unused defaults.' }
    $invalidRejected = $false
    try { Get-MhxProfileDirectory | Out-Null } catch { $invalidRejected = $true }
    if (-not $invalidRejected) { throw 'Relative MHX_HOME was accepted.' }
    [Environment]::SetEnvironmentVariable('MHX_HOME', [NullString]::Value)
    $env:XDG_CONFIG_HOME = 'relative'
    if ((Get-MhxProfileDirectory) -ne $fallbackProfiles) { throw 'Relative XDG_CONFIG_HOME must be ignored.' }
    $env:XDG_CONFIG_HOME = Join-Path $temporary 'xdg-config'
    Write-Host 'PASS bootstrap profile-directory defaults and override precedence'
    # Network seams only: real hash verification and real installer execution.
    $fixturePlan = @{ Version=$build.Version; File=@{ size=(Get-Item $executablePath).Length; sha256=(Get-FileHash $executablePath -Algorithm SHA256).Hash } }
    function Get-MhxToken { return $null }
    function Get-MhxReleasePlan { return $fixturePlan }
    function Save-MhxAsset($Client, $Plan, [string] $Destination) { Copy-Item -LiteralPath $executablePath -Destination $Destination }
    $nativeDirectory = Join-Path $temporary 'native'
    Install-Mhx -InstallDirectory $nativeDirectory -NoRegister
    Install-Mhx -InstallDirectory $nativeDirectory -NoRegister
    if (Test-Path -LiteralPath $expectedProfiles) { throw 'NoRegister created a profile directory.' }
    if ($IsWindows) {
        & (Join-Path $root 'scripts/Register-Mhx.ps1') -BinDirectory $nativeDirectory -WhatIf
        if (Test-Path -LiteralPath $expectedProfiles) { throw 'Registration WhatIf created a profile directory.' }
    }
    $native = Join-Path $nativeDirectory "mhx$extension"
    if ((& $native --mhx-version) -ne $build.Version) { throw 'Installed native version is wrong.' }
    if (((& $native update --status) | ConvertFrom-Json).state -ne 'none') { throw 'A fresh native install has recorded a spurious update.' }
    $alias = Join-Path $nativeDirectory "sdk-info$extension"
    [IO.File]::WriteAllText((Join-Path $nativeDirectory 'sdk-info.mhx'), '{"command":"dotnet","arguments":["--version"]}', $utf8)
    & $native --mhx-alias add sdk-info
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $alias -PathType Leaf)) { throw 'Managed alias creation failed.' }
    $explanation = & $alias --mhx-explain
    if ($LASTEXITCODE -ne 0 -or -not ($explanation -match 'Selected profile: .*sdk-info\.mhx$')) { throw 'Managed alias did not select its own profile.' }
    $aliasSdk = & $alias
    if ($LASTEXITCODE -ne 0 -or -not ($aliasSdk -match '^\d+\.\d+\.\d+')) { throw 'Managed alias did not run the SDK.' }
    & $native --mhx-alias sync --dry-run
    if ($LASTEXITCODE -ne 0) { throw 'Managed alias preview failed.' }
    Write-Host 'PASS installed standalone launcher creates and runs a managed alias'
    if (-not $IsWindows) {
        # Unix registration prints environment instructions; it does not edit
        # shell configuration. Exercise managed defaults without registry writes.
        & $native --mhx-install --directory $nativeDirectory
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $expectedProfiles -PathType Container)) { throw 'Native installer did not create its default XDG profile directory.' }
        $expectedMode = [IO.UnixFileMode]::UserRead -bor [IO.UnixFileMode]::UserWrite -bor [IO.UnixFileMode]::UserExecute
        if ([IO.File]::GetUnixFileMode($expectedProfiles) -ne $expectedMode) { throw 'New profile directory must be private.' }
    }
    $initialHash = (Get-FileHash $native -Algorithm SHA256).Hash
    # A mismatched install record fails before any network request. Exercise the
    # real update/status dispatch and confirm --check leaves that receipt alone.
    $installRecord = [IO.File]::ReadAllText("$native.install.json")
    try {
        $invalid = $installRecord | ConvertFrom-Json
        $invalid.sha256 = '0' * 64
        [IO.File]::WriteAllText("$native.install.json", ($invalid | ConvertTo-Json), $utf8)
        & $native update
        if ($LASTEXITCODE -ne 1) { throw 'Update accepted a mismatched install record.' }
        $failed = (& $native update --status) | ConvertFrom-Json
        if ($failed.state -ne 'failed' -or $failed.exitCode -ne 1) { throw 'Failed native update was not recorded.' }
        & $native update --check
        if ($LASTEXITCODE -ne 1) { throw 'Update check accepted a mismatched install record.' }
        if (((& $native update --status) | ConvertFrom-Json).operationId -ne $failed.operationId) { throw 'Check modified the last update receipt.' }
        if (((& $alias --mhx-update --status) | ConvertFrom-Json).state -ne 'none') { throw 'Alias status leaked from the canonical installation.' }
    } finally { [IO.File]::WriteAllText("$native.install.json", $installRecord, $utf8) }
    $fixturePlan.File.sha256 = '0' * 64
    $rejected = $false
    try { Install-Mhx -InstallDirectory $nativeDirectory -NoRegister } catch { $rejected = $true }
    if (-not $rejected -or (Get-FileHash $native -Algorithm SHA256).Hash -ne $initialHash) { throw 'Corrupt download changed the installation.' }
    $fixturePlan.File.sha256 = $initialHash
    Write-Host 'PASS installer idempotency and checksum failure preservation'

    $feed = Join-Path $temporary 'feed'
    $packPublish = Join-Path $temporary 'pack-publish'
    New-Item -ItemType Directory $feed -Force | Out-Null
    Copy-Item (Join-Path $root "artifacts/packages/MHX.$($build.Version).nupkg") $feed
    & dotnet pack (Join-Path $root 'src/MHX/MHX.csproj') -c Release -o $feed --artifacts-path (Join-Path $temporary 'fixture-build') "-p:Version=$nextVersion" -p:UseAppHost=false "-p:PublishDir=$packPublish$([IO.Path]::DirectorySeparatorChar)" --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Upgrade fixture pack failed.' }
    $nuget = Join-Path $temporary 'nuget.config'
    [IO.File]::WriteAllText($nuget, "<configuration><packageSources><clear/><add key=`"fixture`" value=`"$([Security.SecurityElement]::Escape($feed))`"/></packageSources></configuration>", $utf8)
    $tools = Join-Path $temporary 'tools'
    & dotnet tool install MHX --version $build.Version --tool-path $tools --configfile $nuget
    if ($LASTEXITCODE -ne 0) { throw 'Initial tool installation failed.' }
    $tool = Join-Path $tools "mhx$extension"
    & $tool --mhx-alias add forbidden-tool-copy
    if ($LASTEXITCODE -ne 1 -or (Test-Path (Join-Path $tools "forbidden-tool-copy$extension"))) { throw 'A tool apphost was copied as a managed alias.' }
    $probe = Join-Path $root "tests/MHX.TestProbe/bin/Release/$($build.TargetFramework)/MHX.TestProbe$extension"
    $profile = Join-Path $temporary 'hold.mhx'
    [IO.File]::WriteAllText($profile, (@{command=$probe} | ConvertTo-Json), $utf8)
    $start = [Diagnostics.ProcessStartInfo]::new($tool)
    $start.UseShellExecute = $false
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.ArgumentList.Add('--mhx-config'); $start.ArgumentList.Add($profile)
    $oldProcess = [Diagnostics.Process]::Start($start)
    $ready = $oldProcess.StandardError.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(20)).GetAwaiter().GetResult()
    if (-not $ready.StartsWith('{')) { throw "Installed tool did not start the probe: $ready" }
    $operationId = [Guid]::NewGuid()
    $staging = Join-Path $temporary $operationId.ToString('N')
    New-Item -ItemType Directory $staging -Force | Out-Null
    $payload = Get-ChildItem -LiteralPath (Join-Path $tools '.store') -Recurse -Filter mhx.dll | Select-Object -First 1
    foreach ($name in @('mhx.dll', 'mhx.runtimeconfig.json', 'mhx.deps.json')) { Copy-Item (Join-Path $payload.DirectoryName $name) $staging }
    $package = Join-Path $staging "MHX.$nextVersion.nupkg"
    Copy-Item (Join-Path $feed "MHX.$nextVersion.nupkg") $package
    $dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
    $sdkLine = @(& $dotnet --list-sdks)[-1]
    if ($sdkLine -notmatch '^(\S+)\s+\[(.+)\]$') { throw 'Cannot parse SDK location.' }
    $sdk = Join-Path $Matches[2] "$($Matches[1])/dotnet.dll"
    $request = @{ parentId=$oldProcess.Id; parentStartTicks=$oldProcess.StartTime.ToUniversalTime().Ticks; version=$nextVersion; sha256=(Get-FileHash $package -Algorithm SHA256).Hash; dotnet=$dotnet; sdk=$sdk }
    $scheduled = @{ operationId=$operationId; state='scheduled'; exitCode=$null; version=$nextVersion }
    [IO.File]::WriteAllText("$tool.update-status.json", ($scheduled | ConvertTo-Json), $utf8)
    $requestPath = Join-Path $staging 'request.json'
    [IO.File]::WriteAllText($requestPath, ($request | ConvertTo-Json), $utf8)
    [IO.File]::WriteAllText((Join-Path $staging '.mhx-tool-update'), '1', $utf8)
    $start = [Diagnostics.ProcessStartInfo]::new($dotnet)
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($arg in @((Join-Path $staging 'mhx.dll'), '--mhx-complete-tool-update', $requestPath, $tools)) { $start.ArgumentList.Add($arg) }
    $helper = [Diagnostics.Process]::Start($start)
    $stdout = $helper.StandardOutput.ReadToEndAsync()
    $stderr = $helper.StandardError.ReadToEndAsync()
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    while (-not (Test-Path (Join-Path $staging '.waiting-for-parent'))) {
        if ($helper.HasExited) { throw "Tool updater did not reach the parent-exit handoff: $($stderr.GetAwaiter().GetResult()) $($stdout.GetAwaiter().GetResult())" }
        if ([DateTime]::UtcNow -ge $deadline) { throw 'Tool updater did not reach the parent-exit handoff before the deadline.' }
        Start-Sleep -Milliseconds 20
    }
    if ($helper.HasExited) { throw 'Updater must wait for the running tool to exit.' }
    if (((& $tool update --status) | ConvertFrom-Json).state -ne 'scheduled') { throw 'Missing scheduled status during handoff.' }
    $oldProcess.StandardInput.Close()
    if (-not $oldProcess.WaitForExit(15000)) { throw 'Old tool did not exit.' }
    $oldProcess.Dispose(); $oldProcess = $null
    if (-not $helper.WaitForExit(120000)) { throw 'Tool updater timed out.' }
    $out = $stdout.GetAwaiter().GetResult()
    $err = $stderr.GetAwaiter().GetResult()
    if ($helper.ExitCode -ne 0) { throw "Tool updater failed: $err $out" }
    if ((& $tool --mhx-version) -ne $nextVersion) { throw 'Installed tool did not advance to the new version.' }
    if ((Get-Content (Join-Path $staging 'status.json') -Raw | ConvertFrom-Json).state -ne 'completed') { throw 'Missing completed update status.' }
    $failedId = [Guid]::NewGuid()
    $failedStage = Join-Path $temporary $failedId.ToString('N')
    Move-Item -LiteralPath $staging -Destination $failedStage
    $status = (& $tool update --status) | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $status.state -ne 'completed' -or $status.exitCode -ne 0 -or $status.version -ne $nextVersion) { throw 'Installed tool lost its final update status.' }
    # Even a request that cannot be parsed must produce a durable failed result.
    $scheduled.operationId = $failedId
    [IO.File]::WriteAllText("$tool.update-status.json", ($scheduled | ConvertTo-Json), $utf8)
    $badRequest = Join-Path $failedStage 'request.json'
    [IO.File]::WriteAllText($badRequest, '{', $utf8)
    & $dotnet (Join-Path $failedStage 'mhx.dll') --mhx-complete-tool-update $badRequest $tools
    if ($LASTEXITCODE -ne 1) { throw 'Helper accepted a malformed request.' }
    Remove-Item -LiteralPath $failedStage -Recurse -Force
    $status = (& $tool update --status) | ConvertFrom-Json
    if ($status.state -ne 'failed' -or $status.operationId -ne $failedId.ToString()) { throw 'Lost failed handoff status after staging cleanup.' }
    Write-Host 'PASS real .NET-tool update after the old process exits'
} finally {
    foreach ($process in @($oldProcess, $helper)) {
        if ($process) { if (-not $process.HasExited) { $process.Kill($true); $process.WaitForExit() }; $process.Dispose() }
    }
    foreach ($name in $saved.Keys) {
        # Preserve the difference between an unset variable and an empty one.
        [Environment]::SetEnvironmentVariable($name, ($saved[$name] ?? [NullString]::Value))
    }
    Remove-Item -LiteralPath $temporary -Recurse -Force
}
