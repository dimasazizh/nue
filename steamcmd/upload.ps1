#run with : powershell -ExecutionPolicy Bypass -File .\steamcmd\upload.ps1

[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$Username = $env:STEAM_USERNAME,
    [string]$SteamCmd
)

$ErrorActionPreference = 'Stop'
$VdfPath = Join-Path $PSScriptRoot "nue.vdf"
$vdf = Get-Content -LiteralPath $VdfPath -Raw
if ($vdf -notmatch '(?m)^\s*"appid"\s+"233860"' -or
    $vdf -notmatch '(?m)^\s*"publishedfileid"\s+"3850024629"') {
    throw 'Expected the existing NUE Workshop item 3850024629 for Kenshi in nue.vdf.'
}
if ($vdf -notmatch '(?m)^\s*"contentfolder"\s+"([^"]+)"') {
    throw 'Missing contentfolder in nue.vdf.'
}
$content = $Matches[1].Replace('\\', '\')
foreach ($file in 'meitou.json', 'Nue.Unified.dll', 'NUE (Native UI Enhancement).mod') {
    if (-not (Test-Path -LiteralPath (Join-Path $content $file) -PathType Leaf)) {
        throw "Missing $file in $content"
    }
}

if (-not $SteamCmd) {
    $SteamCmd = 'D:\SteamRIP\SteamCMD\steamcmd.exe'
    if (-not (Test-Path -LiteralPath $SteamCmd -PathType Leaf)) {
        $SteamCmd = 'steamcmd.exe'
    }
}
$exe = (Get-Command -Name $SteamCmd -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
if ($PSCmdlet.ShouldProcess("NUE Workshop item 3850024629", "Upload $content using $exe and $VdfPath")) {
    if ([string]::IsNullOrWhiteSpace($Username)) {
        $Username = Read-Host 'Steam account name'
    }
    if ([string]::IsNullOrWhiteSpace($Username) -or $Username.StartsWith('+')) {
        throw 'Enter a valid Steam account name.'
    }
    & $exe '+login' $Username '+workshop_build_item' $VdfPath '+quit'
    if ($LASTEXITCODE -ne 0) {
        throw "SteamCMD exited with code $LASTEXITCODE."
    }
}
