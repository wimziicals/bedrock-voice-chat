<#
.SYNOPSIS
  Builds the client, launcher and loader and packages the Windows and Linux release zips.

.EXAMPLE
  ./tools/package.ps1 -Version 1.0.0-beta.5

  Writes to dist/:
    BedrockVoiceChat-<version>-Windows.zip   launcher + client
    BedrockVoiceChat-<version>-Linux.zip     loader + client
    SHA256SUMS.txt                           hashes of the zips and of every binary in them
  The GitHub Actions release workflow runs this same script.
#>
param(
    [string]$Version = "0.0.0-dev",
    [string]$OutDir = "dist"
)

$ErrorActionPreference = "Stop"
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') {
    throw "Version '$Version' isn't valid. Use major.minor.patch with an optional suffix, e.g. 1.0.0-beta.5"
}

$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$out = if ([IO.Path]::IsPathRooted($OutDir)) { $OutDir } else { Join-Path $root $OutDir }

# The NativeAOT linker locates Visual Studio through vswhere.exe.
$vswhereDir = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer"
if ((Test-Path $vswhereDir) -and ($env:PATH -notlike "*$vswhereDir*")) {
    $env:PATH = "$vswhereDir;$env:PATH"
}

function Invoke-Step([string]$name, [scriptblock]$cmd) {
    Write-Host "==> $name"
    & $cmd
    if ($LASTEXITCODE -ne 0) { throw "$name failed (exit code $LASTEXITCODE)" }
}

if (Test-Path $out) { Remove-Item -Recurse -Force $out }
$pub = Join-Path $out "publish"

Invoke-Step "Publish client" { dotnet publish (Join-Path $root "BedrockVoiceChat.Client") -c Release "-p:Version=$Version" -o (Join-Path $pub "client") }
Invoke-Step "Publish launcher" { dotnet publish (Join-Path $root "BedrockVoiceChat.Launcher") -c Release "-p:Version=$Version" -o (Join-Path $pub "launcher") }
Invoke-Step "Build loader" { cmd /c "`"$(Join-Path $root 'BedrockVoiceChat.Loader\build.bat')`" $Version" }

$client = Join-Path $pub "client\BedrockVoiceChat.Client.dll"
$launcher = Join-Path $pub "launcher\BedrockVoiceChat.Launcher.exe"
$loader = Join-Path $root "BedrockVoiceChat.Loader\BedrockVoiceChat.Loader.dll"
$common = @{
    (Join-Path $root "LICENSE")                 = "LICENSE.txt"
    (Join-Path $root "THIRD-PARTY-NOTICES.txt") = "THIRD-PARTY-NOTICES.txt"
}

$packages = [ordered]@{
    "Windows" = @{ $launcher = "BedrockVoiceChat.Launcher.exe"; $client = "BedrockVoiceChat.Client.dll"; (Join-Path $root "packaging\README-Windows.txt") = "README.txt" }
    "Linux"   = @{ $loader = "BedrockVoiceChat.Loader.dll"; $client = "BedrockVoiceChat.Client.dll"; (Join-Path $root "packaging\README-Linux.txt") = "README.txt" }
}

$sums = [System.Collections.Generic.List[string]]::new()
foreach ($bin in @($launcher, $client, $loader)) {
    $sums.Add("$((Get-FileHash $bin -Algorithm SHA256).Hash.ToLowerInvariant())  $(Split-Path $bin -Leaf)")
}

foreach ($platform in $packages.Keys) {
    $stage = Join-Path $out "stage\$platform"
    New-Item -ItemType Directory -Force $stage | Out-Null
    $files = $packages[$platform] + $common
    foreach ($src in $files.Keys) {
        Copy-Item $src (Join-Path $stage $files[$src])
    }
    $zip = Join-Path $out "BedrockVoiceChat-$Version-$platform.zip"
    Compress-Archive -Path (Join-Path $stage "*") -DestinationPath $zip
    $sums.Add("$((Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant())  $(Split-Path $zip -Leaf)")
    Write-Host "==> $(Split-Path $zip -Leaf)"
}

Set-Content -Path (Join-Path $out "SHA256SUMS.txt") -Value $sums -Encoding ascii
Remove-Item -Recurse -Force (Join-Path $out "stage"), $pub
Get-Content (Join-Path $out "SHA256SUMS.txt")
