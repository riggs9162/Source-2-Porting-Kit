<#
.SYNOPSIS
Builds the V4 host, its agent entry points and every discovered add-on.

.DESCRIPTION
Every project is built in one parallel MSBuild run. When that run fails, each project is built again on its own, so the failing
add-on gets its error marker under obj/ and, with -ContinueOnAddonError, the other add-ons still build.

A successful build records a fingerprint of every source file under src/ and addons/. When nothing has changed since, the build
is skipped without starting MSBuild. Pass -Force to build anyway.
#>
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$ContinueOnAddonError,
    [switch]$AgentsOnly,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

<#
.SYNOPSIS
Returns the add-ons whose manifests name a project, with the paths their build marks errors at.
#>
function Get-AddonProject {
    $addonsRoot = Join-Path $PSScriptRoot 'addons'
    if (!(Test-Path -LiteralPath $addonsRoot -PathType Container)) { return }
    foreach ($addonDirectory in Get-ChildItem -LiteralPath $addonsRoot -Directory | Sort-Object Name) {
        $manifestPath = Join-Path $addonDirectory.FullName 'addon.json'
        if (!(Test-Path -LiteralPath $manifestPath -PathType Leaf)) { continue }
        $entry = [pscustomobject]@{
            Id = $addonDirectory.Name
            Project = $null
            ErrorPath = Join-Path $addonDirectory.FullName 'obj/v4-build-error.txt'
            Problem = $null
        }
        try {
            $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
            if ($manifest.id) { $entry.Id = $manifest.id }
            if ($manifest.project) {
                $project = [IO.Path]::GetFullPath((Join-Path $addonDirectory.FullName $manifest.project))
                $addonRoot = $addonDirectory.FullName + [IO.Path]::DirectorySeparatorChar
                if (!$project.StartsWith($addonRoot, [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetExtension($project) -ne '.csproj') {
                    throw "The project for $($entry.Id) must be inside its add-on folder."
                }
                $entry.Project = $project
            }
        }
        catch {
            $entry.Problem = $_.Exception.Message
        }
        $entry
    }
}

<#
.SYNOPSIS
Hashes the path, size and write time of every file a build reads, so any edit, addition or deletion changes the result.
#>
function Get-SourceFingerprint([string[]]$Projects) {
    $root = $PSScriptRoot
    $lines = [Collections.Generic.List[string]]::new()
    $lines.Add("configuration=$Configuration")
    foreach ($project in $Projects) { $lines.Add("project=$project") }
    $files = foreach ($folder in 'src', 'addons') {
        $path = Join-Path $root $folder
        if (Test-Path -LiteralPath $path) {
            Get-ChildItem -LiteralPath $path -Recurse -File -Force |
                Where-Object { $_.FullName.Substring($root.Length) -notmatch '[\\/](bin|obj)[\\/]' }
        }
    }
    $files = @($files) + @(Get-Item -LiteralPath (Join-Path $root 'Directory.Build.props'), (Join-Path $root 'global.json'), $PSCommandPath -ErrorAction SilentlyContinue)
    foreach ($file in $files | Sort-Object FullName) {
        $lines.Add("$($file.FullName.Substring($root.Length))|$($file.Length)|$($file.LastWriteTimeUtc.Ticks)")
    }
    $bytes = [Text.Encoding]::UTF8.GetBytes(($lines -join "`n"))
    $sha = [Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '') } finally { $sha.Dispose() }
}

<#
.SYNOPSIS
Builds every project in one parallel MSBuild run through a generated solution, and returns whether it succeeded.

.DESCRIPTION
The solution must list every project, libraries included. A solution builds a referenced project it does not list without the
chosen configuration, so a Release desktop would ship a Debug Kit.Core and then load the Debug add-ons.
#>
function Invoke-CombinedBuild([string[]]$Projects, [string]$SolutionPath) {
    $entries = $Projects | ForEach-Object { '  <Project Path="{0}" />' -f [Security.SecurityElement]::Escape($_) }
    [IO.File]::WriteAllText($SolutionPath, "<Solution>`n$($entries -join "`n")`n</Solution>`n")
    & dotnet build $SolutionPath -c $Configuration --nologo -v quiet -m | Out-Host
    $LASTEXITCODE -eq 0
}

Push-Location -LiteralPath $PSScriptRoot
try {
    $hostProjects = @(Get-ChildItem -Path (Join-Path $PSScriptRoot 'src/*/*.csproj') | Sort-Object FullName | ForEach-Object FullName |
        Where-Object { !$AgentsOnly -or $_ -notlike '*Kit.Desktop.csproj' })
    $addons = @(Get-AddonProject)
    $addonProjects = @($addons | Where-Object { $_.Project -and !$_.Problem } | ForEach-Object Project)
    $allProjects = @($hostProjects) + $addonProjects

    $stateFolder = Join-Path $PSScriptRoot 'obj'
    New-Item -ItemType Directory -Path $stateFolder -Force | Out-Null
    $scope = if ($AgentsOnly) { 'agents' } else { 'all' }
    $stampPath = Join-Path $stateFolder "build-$Configuration-$scope.txt"
    $fingerprint = Get-SourceFingerprint $allProjects
    $outputsExist = @($allProjects | Where-Object { !(Test-Path -LiteralPath (Join-Path (Split-Path -Parent $_) "bin/$Configuration")) }).Count -eq 0
    $unchanged = !$Force -and $outputsExist -and !($addons | Where-Object Problem) -and
        (Test-Path -LiteralPath $stampPath) -and (Get-Content -LiteralPath $stampPath -Raw).Trim() -eq $fingerprint
    if ($unchanged) {
        Write-Host 'Nothing changed since the last build.'
        return
    }

    $succeeded = Invoke-CombinedBuild $allProjects (Join-Path $stateFolder "v4-$scope.slnx")
    if (!$succeeded) {
        Write-Warning 'The combined build failed. Building each project on its own to find the one that broke.'
        foreach ($project in $hostProjects) {
            & dotnet build $project -c $Configuration --nologo -v quiet
            if ($LASTEXITCODE -ne 0) { throw "Could not build $project" }
        }
    }

    $failed = $false
    foreach ($addon in $addons) {
        try {
            if ($addon.Problem) { throw $addon.Problem }
            if ($addon.Project -and !$succeeded) {
                Write-Host "Building add-on: $($addon.Id)"
                & dotnet build $addon.Project -c $Configuration --nologo -v quiet
                if ($LASTEXITCODE -ne 0) { throw "Could not build add-on: $($addon.Id). See the build output for compiler errors." }
            }
            if (Test-Path -LiteralPath $addon.ErrorPath) { Remove-Item -LiteralPath $addon.ErrorPath }
        }
        catch {
            $failed = $true
            New-Item -ItemType Directory -Path (Split-Path -Parent $addon.ErrorPath) -Force | Out-Null
            [IO.File]::WriteAllText($addon.ErrorPath, $_.Exception.Message)
            if (!$ContinueOnAddonError) { throw }
            Write-Warning $_.Exception.Message
        }
    }

    if (!$failed) {
        [IO.File]::WriteAllText($stampPath, $fingerprint)
        if (!$AgentsOnly) { [IO.File]::WriteAllText((Join-Path $stateFolder "build-$Configuration-agents.txt"), (Get-SourceFingerprint (@($allProjects) | Where-Object { $_ -notlike '*Kit.Desktop.csproj' }))) }
    }
    elseif (Test-Path -LiteralPath $stampPath) {
        Remove-Item -LiteralPath $stampPath
    }
}
finally {
    Pop-Location
}
