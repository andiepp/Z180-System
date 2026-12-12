<#
.SYNOPSIS
    Builds Z180 Studio as one self-contained Z180Studio.exe, installs it and puts a shortcut on
    the desktop.

.DESCRIPTION
    1. Runs the tests without the real board and the long exercisers (skip with -SkipTests).
    2. Publishes src\Z180.Studio for Windows x64, self-contained, single file (no .NET installation
       needed) into dist\Z180Studio, with the SCM ROM image (roms), the runtime and graphics
       library (lib\scm) and the examples.
    3. Copies it to %LocalAppData%\Programs\Z180 Studio - the shortcut starts that copy, so a later
       build in the repository does not disturb a running application - and creates the desktop
       shortcut "Z180 Studio" (skip with -NoShortcut).
    Settings stay in %AppData%\Z180 Studio. The toolchain (zmac, z88dk) is installed to %LocalAppData%\Programs\Z180-Toolchain.

.EXAMPLE
    & .\tools\Publish-Z180Studio.ps1
#>
[CmdletBinding()]
param(
    [switch] $SkipTests,
    [switch] $NoShortcut
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$dist = Join-Path $root 'dist\Z180Studio'
$install = Join-Path $env:LOCALAPPDATA 'Programs\Z180 Studio'

function Step($text) { Write-Host "`n=== $text" -ForegroundColor Cyan }

if (-not $SkipTests) {
    Step 'Tests'
    dotnet test (Join-Path $root 'tests\Z180.Core.Tests') -c Release --nologo -v quiet --filter 'Category!=Long&Category!=Board&Category!=BoardWifi&Category!=Az80Board'
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed; nothing published.' }
}

Step 'Publish'
Remove-Item $dist -Recurse -Force -ErrorAction SilentlyContinue
dotnet publish (Join-Path $root 'src\Z180.Studio\Z180.Studio.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o $dist --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }
$exe = Join-Path $dist 'Z180Studio.exe'
foreach ($f in 'roms\SCM-S6-2022-10-16-Monitor-v131-BIOS-v131-SC126.hex', 'roms\SCM-100-R1-aZ80-EfexMon11.hex', 'examples\aZ80\c\leds\leds.c', 'lib\scm\scm_runtime.asm', 'lib\scm\gfx.c', 'lib\scm\vdp.c', 'lib\scm\vgfx.c', 'lib\scm\vgame.h', 'examples\c\vdp_games\lanes\lanes.c', 'examples\c\hello\hello.c') {
    if (-not (Test-Path (Join-Path $dist $f))) { throw "$f was not published." }
}
# build output of the examples (copies of the runtime, .hex, .lis) does not belong in the program folder
$builds = @(Get-ChildItem (Join-Path $dist 'examples') -Directory -Recurse -Filter build)
if ($builds.Count -gt 0) { throw "build folders were published: $($builds.FullName -join ', ')" }
$version = (Get-Item $exe).VersionInfo.ProductVersion
Write-Host ("{0}  {1:N1} MB, version {2}" -f $exe, ((Get-Item $exe).Length / 1MB), $version)

Step 'Install'
if (Get-Process Z180Studio -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$install*" }) {
    throw "Z180 Studio is running from $install - close it and run this script again."
}
New-Item -ItemType Directory -Force $install | Out-Null
Copy-Item (Join-Path $dist '*') $install -Recurse -Force
Write-Host "installed to $install"
$tools = Join-Path $env:LOCALAPPDATA 'Programs\Z180-Toolchain'   # no space in the name: z88dk needs that
New-Item -ItemType Directory -Force $tools | Out-Null
Copy-Item (Join-Path $root 'toolchain\*') $tools -Recurse -Force
Write-Host "toolchain in $tools"

if (-not $NoShortcut) {
    $desktop = [Environment]::GetFolderPath('Desktop')
    $link = Join-Path $desktop 'Z180 Studio.lnk'
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($link)
    $shortcut.TargetPath = Join-Path $install 'Z180Studio.exe'
    $shortcut.WorkingDirectory = $install
    $shortcut.IconLocation = (Join-Path $install 'Z180Studio.exe') + ',0'
    $shortcut.Description = 'Z180 Studio: editor, assembler, C compiler, simulator and debugger for the SC126 Z180 system'
    $shortcut.Save()
    Write-Host "shortcut $link"
}
