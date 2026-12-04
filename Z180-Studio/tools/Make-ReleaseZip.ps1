<#
.SYNOPSIS
    Makes the ready-to-run zip of Z180 Studio for a GitHub release.
.DESCRIPTION
    Takes the program that Publish-Z180Studio.ps1 published to dist\Z180Studio (run that first) and packs it
    with the toolchain, the manual and a short readme into dist\Z180Studio-<version>-win-x64.zip. Unpack the
    zip and start Z180Studio.exe: no Visual Studio, .NET or other installation is needed.
.EXAMPLE
    & .\tools\Make-ReleaseZip.ps1
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$app = Join-Path $root 'dist\Z180Studio'
$exe = Join-Path $app 'Z180Studio.exe'
if (-not (Test-Path $exe)) { throw 'dist\Z180Studio\Z180Studio.exe is missing: run Publish-Z180Studio.ps1 first.' }

# the published program must be the checked-out version
$product = (Get-Item $exe).VersionInfo.ProductVersion
$version = ([regex]::Match((Get-Content (Join-Path $root 'src\Z180.Studio\Z180.Studio.csproj') -Raw), '<Version>([^<]+)</Version>')).Groups[1].Value
if ($product -notlike "$version+*") { throw "dist holds $product, the project is $version - run Publish-Z180Studio.ps1 first." }

$name = "Z180Studio-$version-win-x64"
$staging = Join-Path $root "dist\$name"
$zip = "$staging.zip"
if (Test-Path $staging) { throw "$staging exists: delete it first." }
if (Test-Path $zip) { throw "$zip exists: delete it first." }

$folder = Join-Path $staging "Z180Studio-$version"      # no space: z88dk
New-Item -ItemType Directory $folder | Out-Null
Copy-Item (Join-Path $app '*') $folder -Recurse
Copy-Item (Join-Path $root 'toolchain') $folder -Recurse
Copy-Item (Join-Path $root '..\docs\Z180 Studio Manual.pdf') $folder
Copy-Item (Join-Path $root '..\LICENSE') $folder
@"
Z180 Studio $version
====================

Editor, assembler, C compiler, simulator and debugger for the SC126 (Z180) and aZ80 (Z80) systems.

Start:  Z180Studio.exe   (Windows 10 or 11, 64 bit; nothing else to install)
Manual: Z180 Studio Manual.pdf, or F1 in the program
Folder: unpack the whole zip to a folder you can write to, best without spaces in its path
        (the C compiler z88dk does not like spaces). Keep all folders beside Z180Studio.exe.

Windows may warn about an unknown publisher, because the program is not signed:
"More info", "Run anyway".

Licence: LICENSE (MIT) for Z180 Studio itself.
Third-party software keeps its own terms: toolchain\README.md and toolchain\z88dk\LICENSE
(zmac, z88dk, SDCC), roms\SCM-Copyright.txt (Small Computer Monitor; the aZ80 ROM image also
holds EfexMon 1.1 by M. Peker).
"@ -replace "`r?`n", "`r`n" | Out-File (Join-Path $folder 'README.txt') -Encoding ascii

Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::Open($zip, 'Create')
try {
    foreach ($f in Get-ChildItem $staging -Recurse -File) {
        $entry = $f.FullName.Substring($staging.Length + 1).Replace('\', '/')
        [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $f.FullName, $entry, 'Optimal')
    }
}
finally { $archive.Dispose() }

$hash = (Get-FileHash $zip -Algorithm SHA256).Hash
Write-Host ("{0}  {1:N1} MB" -f $zip, ((Get-Item $zip).Length / 1MB))
Write-Host "version $product"
Write-Host "SHA256  $hash"
