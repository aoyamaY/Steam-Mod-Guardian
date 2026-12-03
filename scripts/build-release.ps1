[CmdletBinding()]
param([switch]$SkipUiSmoke, [switch]$TestInstaller, [string]$InstallerCompiler)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $root
$version = ([xml](Get-Content -Raw -LiteralPath 'Guardian.App/Steam Mod Guardian.csproj')).Project.PropertyGroup.Version
$dist = Join-Path $root 'dist'
$name = "SteamModGuardian-$version-win-x64-portable"
$publish = Join-Path $dist $name
$zip = Join-Path $dist "$name.zip"
$setup = Join-Path $dist "SteamModGuardian-$version-win-x64-setup.exe"
# Pass literal tokens as an explicit array; PowerShell function argument binding
# must not interpret MSBuild switches (such as -p:PublishSingleFile=false).
function Invoke-Dotnet {
    param([Parameter(Mandatory=$true)][string[]]$Arguments)
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed: $LASTEXITCODE" }
}
function Invoke-WindowsProgram {
    param([string]$Path, [string[]]$Arguments, [int]$TimeoutMs = 60000)
    $p = Start-Process -FilePath $Path -ArgumentList $Arguments -PassThru -WindowStyle Hidden
    if (-not $p.WaitForExit($TimeoutMs)) { try { $p.Kill() } catch {}; throw "Process timed out: $Path" }
    $p.Refresh()
    if ($p.ExitCode -ne 0) { throw "Process failed: $Path ($($p.ExitCode))" }
}
function Smoke([string]$arg, [string]$directory = $publish) {
    Invoke-WindowsProgram -Path (Join-Path $directory 'Steam Mod Guardian.exe') -Arguments $arg
}
function Write-Checksum([string]$path) {
    $sha = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
    "$sha  $(Split-Path -Leaf $path)" | Set-Content -LiteralPath "$path.sha256" -Encoding ascii
    Write-Host "$path (SHA256 $sha)"
}
function Remove-BuildDirectory([string]$parent, [string]$name) {
    $directory = Get-Item -LiteralPath $parent -Force
    if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Refusing to remove build files through a reparse point: $($directory.FullName)"
    }
    $base = $directory.FullName
    $path = Join-Path $base $name
    if (-not (Test-Path -LiteralPath $path)) { return }
    $item = Get-Item -LiteralPath $path -Force
    if (-not $item.PSIsContainer -or $item.Parent.FullName -ne $base -or
        ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Refusing to remove a directory outside its build location: $path"
    }
    Remove-Item -LiteralPath $item.FullName -Recurse -Force
}
function Test-SetupPackage {
    $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{778EBA40-F2B8-4E14-91B3-786244485AB8}_is1'
    if (Test-Path -LiteralPath $key) { throw 'Installer smoke test requires an account without an existing Steam Mod Guardian installation.' }
    $target = Join-Path $env:TEMP ("guardian-setup-test-" + [Guid]::NewGuid().ToString('N'))
    $uninstaller = Join-Path $target 'unins000.exe'
    $quiet = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')
    try {
        Invoke-WindowsProgram -Path $setup -Arguments ($quiet + @('/SP-', '/NOICONS', ('/DIR="' + $target + '"'))) -TimeoutMs 120000
        foreach ($file in @('Steam Mod Guardian.exe','coreclr.dll','rules/guardian.yar','unins000.exe')) {
            if (-not (Test-Path -LiteralPath (Join-Path $target $file) -PathType Leaf)) { throw "Installer is missing $file" }
        }
        Smoke '--smoke-test-runtime' $target
    }
    finally {
        if (Test-Path -LiteralPath $uninstaller) {
            # Inno's uninstaller relaunches itself from a temporary directory.
            $p = Start-Process -FilePath $uninstaller -ArgumentList $quiet -PassThru -WindowStyle Hidden -Wait
            if ($p.ExitCode -ne 0) { throw "Uninstaller failed ($($p.ExitCode))" }
        }
    }
    if ((Test-Path -LiteralPath $key) -or (Test-Path -LiteralPath (Join-Path $target 'Steam Mod Guardian.exe'))) {
        throw 'Uninstall did not remove the installation.'
    }
    Write-Host 'Installer and uninstaller smoke tests passed.'
}
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'Install .NET 8 SDK to build.' }
if ($env:OS -ne 'Windows_NT') { throw 'Run the release build on Windows.' }
New-Item -ItemType Directory -Force -Path $dist | Out-Null
Remove-BuildDirectory $dist $name
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
if (Test-Path -LiteralPath "$zip.sha256") { Remove-Item -LiteralPath "$zip.sha256" -Force }
if (Test-Path -LiteralPath $setup) { Remove-Item -LiteralPath $setup -Force }
if (Test-Path -LiteralPath "$setup.sha256") { Remove-Item -LiteralPath "$setup.sha256" -Force }
Invoke-Dotnet -Arguments @('--version')
Invoke-Dotnet -Arguments @('run', '--project', 'Guardian.Tests/Guardian.Tests.csproj', '-c', 'Release')
$publishArguments = @(
    'publish'
    'Guardian.App/Steam Mod Guardian.csproj'
    '-c'
    'Release'
    '-r'
    'win-x64'
    '--self-contained'
    'true'
    '-p:PublishSingleFile=false'
    '-p:PublishTrimmed=false'
    '-p:DebugType=none'
    '-p:DebugSymbols=false'
    '-o'
    $publish
)
Invoke-Dotnet -Arguments $publishArguments
foreach ($file in @('README.md','README.zh-CN.md','LICENSE','THIRD-PARTY-NOTICES.txt','diagnose.bat','SECURITY.md')) { Copy-Item -LiteralPath (Join-Path $root $file) -Destination $publish }
Copy-Item -LiteralPath (Join-Path $root 'rules') -Destination $publish -Recurse
$assetsDir = Join-Path $publish 'Guardian.App/Assets'; New-Item -ItemType Directory -Force -Path $assetsDir | Out-Null
Copy-Item -LiteralPath (Join-Path $root 'Guardian.App/Assets/AppIcon.png') -Destination $assetsDir
foreach ($file in @('CHANGELOG.md','CONTRIBUTING.md')) { Copy-Item -LiteralPath (Join-Path $root $file) -Destination $publish }
# Preserve SDK runtime notices and collect available NuGet package license files.
$licenseDir = Join-Path $publish 'licenses'; New-Item -ItemType Directory -Force -Path $licenseDir | Out-Null
$assets = Get-Content -LiteralPath 'Guardian.App/obj/project.assets.json' -Raw | ConvertFrom-Json
foreach ($lib in $assets.libraries.PSObject.Properties) {
    if ($lib.Value.type -ne 'package') { continue }
    foreach ($folder in $assets.packageFolders.PSObject.Properties.Name) {
        $package = Join-Path $folder $lib.Value.path
        if (-not (Test-Path -LiteralPath $package)) { continue }
        foreach ($notice in Get-ChildItem -LiteralPath $package -File | Where-Object { $_.Name -match '^(license|notice|third.?party)' }) {
            $prefix = $lib.Name -replace '[^a-zA-Z0-9._-]', '_'
            Copy-Item -LiteralPath $notice.FullName -Destination (Join-Path $licenseDir "$prefix-$($notice.Name)")
        }
        break
    }
}
Smoke '--smoke-test-runtime'
if (-not $SkipUiSmoke) { Smoke '--smoke-test-ui' } else { Write-Warning 'WPF smoke test skipped explicitly; validate on an interactive Windows desktop before release.' }
@('Steam Mod Guardian portable package',"Version: $version",'Extract the entire ZIP and run Steam Mod Guardian.exe. No installer or .NET runtime installation required.',"UI smoke test skipped: $SkipUiSmoke",'This is not an antivirus or sandbox. Read README and SECURITY.md.') | Set-Content -LiteralPath (Join-Path $publish 'START-HERE.txt') -Encoding UTF8
Compress-Archive -LiteralPath $publish -DestinationPath $zip -CompressionLevel Optimal
Write-Checksum $zip

$compilerTemp = $null
try {
    if (-not $InstallerCompiler) {
        $compilerTemp = "guardian-inno-" + [Guid]::NewGuid().ToString('N')
        $toolDirectory = (New-Item -ItemType Directory -Path (Join-Path $env:TEMP $compilerTemp)).FullName
        $download = Join-Path $toolDirectory 'innosetup.exe'
        $compilerDirectory = Join-Path $toolDirectory 'compiler'
        $url = 'https://github.com/jrsoftware/issrc/releases/download/is-6_7_4/innosetup-6.7.4.exe'
        Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $download -TimeoutSec 120
        if ((Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash -ne 'a549929319f9120716677c685535ca4671e4b937b5fdc87e2585f32d8eb30e8c') {
            throw 'Inno Setup download checksum mismatch.'
        }
        Invoke-WindowsProgram -Path $download -Arguments @('/SP-', '/PORTABLE=1', '/CURRENTUSER', '/VERYSILENT',
            '/SUPPRESSMSGBOXES', '/NORESTART', ('/DIR="' + $compilerDirectory + '"'))
        $InstallerCompiler = Join-Path $compilerDirectory 'ISCC.exe'
    }
    $compiler = (Resolve-Path -LiteralPath $InstallerCompiler).ProviderPath
    Write-Host "Compiling $setup"
    & $compiler '/Q' "/DAppVersion=$version" "/DPublishDir=$publish" "/O$dist" (Join-Path $PSScriptRoot 'installer.iss')
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $setup -PathType Leaf)) { throw 'Installer compilation failed.' }
    if ($TestInstaller) { Test-SetupPackage }
    Write-Checksum $setup
}
finally {
    if ($compilerTemp) { Remove-BuildDirectory $env:TEMP $compilerTemp }
}
