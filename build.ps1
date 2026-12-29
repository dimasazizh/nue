#run with : powershell -ExecutionPolicy Bypass -File .\build.ps1 -Deploy  

[CmdletBinding()]
param(
    [string]$Version,
    [switch]$Zip,
    [switch]$Deploy,
    [string]$MeitouDir = $env:MEITOU_DIR,
    [string]$ModsDir = 'C:\Portable\Kenshi\mods'
)

$ErrorActionPreference = 'Stop'
$manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'meitou/Unified/meitou.json') -Raw | ConvertFrom-Json
if ([string]::IsNullOrWhiteSpace($Version)) { $Version = $manifest.version }
$Version = $Version.Trim()
if ($Version -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') {
    throw 'Use a three-part version such as 2.0.0.'
}
if ($manifest.gameVersion -notmatch '^>=(\d+\.\d+\.\d+)$') { throw 'Expected a minimum MeitouClient version in meitou.json.' }
$baseline = $Matches[1]
if ([string]::IsNullOrWhiteSpace($MeitouDir)) {
    $roots = 'C:\Portables\MeitouKenshi\versions', 'C:\Portables\Kenshi\versions', 'C:\Portable\MeitouKenshi\versions', 'C:\Portable\Kenshi\versions'
    $clientVersion = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'meitou/Unified/client-version.txt') -Raw).Trim()
    if ($clientVersion -notmatch '^\d+\.\d+\.\d+$' -or [version]$clientVersion -lt [version]$baseline) {
        throw 'Invalid MeitouClient reference version.'
    }
    $installed = foreach ($root in $roots) {
        if (Test-Path -LiteralPath $root -PathType Container) {
            Get-ChildItem -LiteralPath $root -Directory |
                Where-Object { $_.Name -match '^\d+\.\d+\.\d+$' -and [version]$_.Name -ge [version]$clientVersion }
        }
    }
    # Prefer the same reference release as CI, falling back to newer installations.
    $candidate = $installed | Sort-Object { $_.Name -eq $clientVersion }, { [version]$_.Name } -Descending | Select-Object -First 1
    if (!$candidate) { throw "Install MeitouClient $clientVersion or newer, or pass -MeitouDir for a compatible version ($baseline or newer)." }
    $MeitouDir = $candidate.FullName
}
foreach ($file in 'MeitouClient.dll','Meitou.Core.dll','Meitou.Simulation.dll','Meitou.Data.dll','0Harmony.dll') {
    if (!(Test-Path -LiteralPath (Join-Path $MeitouDir $file) -PathType Leaf)) {
        throw "Missing $file in $MeitouDir. Pass -MeitouDir pointing to a MeitouClient installation ($baseline or newer)."
    }
}
$MeitouDir = (Resolve-Path -LiteralPath $MeitouDir).ProviderPath
if ($Deploy -and !(Test-Path -LiteralPath $ModsDir -PathType Container)) {
    throw "Kenshi mods folder missing. Pass -ModsDir to specify its location."
}

$mod = 'NUE (Native UI Enhancement)'
$release = Join-Path $PSScriptRoot "bin/Release/$Version"
$compiled = Join-Path $release 'compiled'
$project = Join-Path $PSScriptRoot 'meitou/Unified/Unified.csproj'
dotnet build $project --configuration Release --output $compiled --nologo "-p:MeitouDir=$MeitouDir" "-p:Version=$Version"
if ($LASTEXITCODE -ne 0) { throw "NUE compilation failed with exit code $LASTEXITCODE." }
$dll = Join-Path $compiled 'Nue.Unified.dll'
if ([Reflection.AssemblyName]::GetAssemblyName($dll).Version.ToString() -ne "$Version.0") {
    throw 'The assembly version does not match the requested mod version.'
}

# Always package a fresh directory so a rebuild cannot include obsolete files.
$stage = Join-Path $release $mod
if (Test-Path -LiteralPath $stage) {
    foreach ($folder in 'bin', 'bin/Release', "bin/Release/$Version") {
        $parent = Get-Item -LiteralPath (Join-Path $PSScriptRoot $folder)
        if ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected link at $parent." }
    }
    $existing = Get-Item -LiteralPath $stage
    if (!$existing.PSIsContainer -or ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        !(Test-Path -LiteralPath (Join-Path $stage 'Nue.Unified.dll') -PathType Leaf)) {
        throw "Unexpected output folder at $stage. Move it aside before rebuilding."
    }
    Remove-Item -LiteralPath $stage -Recurse -Force
}
New-Item -ItemType Directory -Path $stage | Out-Null
Copy-Item -LiteralPath $dll -Destination $stage
foreach ($asset in "$mod.mod", "_$mod.img", "_$mod.info") {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "$mod/$asset") -Destination $stage -Recurse
}
$items = Join-Path $PSScriptRoot "$mod/items"
Copy-Item -LiteralPath $items -Destination $stage -Recurse -Force
# Package GUI graphics, image definitions, pointers and fonts while excluding legacy skin and layout overrides.
$gui = Join-Path $stage 'gui'
New-Item -ItemType Directory -Path $gui | Out-Null
$guiGfx = Join-Path $PSScriptRoot "$mod/gui/gfx"
Copy-Item -LiteralPath $guiGfx -Destination $gui -Recurse
$guiFiles = @(
    Get-ChildItem -LiteralPath $guiGfx -File -Recurse | ForEach-Object {
        'gui/gfx/' + $_.FullName.Substring($guiGfx.Length + 1).Replace('\','/')
    }
)
$guiImages = Join-Path $gui 'images'
New-Item -ItemType Directory -Path $guiImages | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot "$mod/gui/images/kenshi_images.xml") -Destination $guiImages
$guiFiles += 'gui/images/kenshi_images.xml'
$guiPointers = Join-Path $gui 'pointer'
New-Item -ItemType Directory -Path $guiPointers | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot "$mod/gui/pointer/kenshi_pointers.xml") -Destination $guiPointers
$guiFiles += 'gui/pointer/kenshi_pointers.xml'
$guiFonts = Join-Path $gui 'fonts'
New-Item -ItemType Directory -Path $guiFonts | Out-Null
foreach ($fontFile in 'kenshi_fonts.xml', 'Retro Floral.ttf') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "$mod/gui/fonts/$fontFile") -Destination $guiFonts
    $guiFiles += "gui/fonts/$fontFile"
}
# Native banner and loading renderers also look up the original font name directly.
Copy-Item -LiteralPath (Join-Path $guiFonts 'Retro Floral.ttf') -Destination (Join-Path $guiFonts 'MailartRubberstamp-Regular.ttf')
$guiFiles += 'gui/fonts/MailartRubberstamp-Regular.ttf'
$art = Join-Path $stage 'artwork'
New-Item -ItemType Directory -Path $art | Out-Null
$images = @('Sands.jpeg', 'window.png', 'nue_bg_on.png', 'nue_bg_off.png', 'nue_trash.png', 'nue_build_menu_icons.png', 'nue_build_menu_icons_selected.png', 'nue_gear_slots.png', 'nue_portrait_bite.png', 'nue_portrait_selection_combat.png')
$images += 'nue_gear_slots_light.png'
$images += 'nue_fallout.png', 'nue_hud_fallout.png'
foreach ($command in 'block','hold','passive','jobs','ranged','taunt','sneak','rescue','medic','prospect') {
    $images += "nue_icon_$command.png"
}
foreach ($image in $images) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "artwork/$image") -Destination $art
}
$manifest.version = $Version
[IO.File]::WriteAllText((Join-Path $stage 'meitou.json'), ($manifest | ConvertTo-Json -Depth 8), [Text.UTF8Encoding]::new($false))
Write-Host "Mod folder: $stage"

if ($Zip) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $beta = Join-Path $PSScriptRoot '# beta dlls build'
    New-Item -Path $beta -ItemType Directory -Force | Out-Null
    $archive = Join-Path $beta "NUE-Unified-$Version.zip"
    $zipPath = Join-Path $release ("package-" + [guid]::NewGuid().ToString('N') + '.zip')
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zipPath, [IO.Compression.CompressionLevel]::Optimal, $true)
    $archiveZip = [IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
      # Windows PowerShell and PowerShell 7 can use different ZIP path separators.
      $entries = @{}
      foreach ($entry in $archiveZip.Entries) { $entries[$entry.FullName.Replace('\','/')] = $true }
      $required = @("$mod.mod", 'meitou.json', 'Nue.Unified.dll', "_$mod.info", "_$mod.img")
      foreach ($image in $images) { $required += "artwork/$image" }
      $required += $guiFiles
      $required += @(Get-ChildItem -LiteralPath $items -Recurse -Force | ForEach-Object {
          $relative = 'items/' + $_.FullName.Substring($items.Length + 1).Replace('\','/')
          if (!$_.PSIsContainer) { $relative }
          elseif (!(Get-ChildItem -LiteralPath $_.FullName -Force | Select-Object -First 1)) { "$relative/" }
      })
      foreach ($file in $required) {
          if (!$entries.ContainsKey("$mod/$file")) { throw "The package is missing $file." }
      }
      if ($entries.Count -ne $required.Count) { throw 'Unexpected files in native package.' }
      $assemblies = @($archiveZip.Entries | Where-Object Name -Like '*.dll')
      if ($assemblies.Count -ne 1) { throw 'The ZIP should contain only the NUE assembly.' }
    } finally {
      $archiveZip.Dispose()
    }
    Move-Item -LiteralPath $zipPath -Destination $archive -Force
    $digest = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
    Write-Host "ZIP: $archive"
    Write-Host "SHA-256: $digest"
    if ($env:GITHUB_OUTPUT) {
        "path=$($archive.Replace('\','/'))" >> $env:GITHUB_OUTPUT
        "sha256=$digest" >> $env:GITHUB_OUTPUT
    }
}

if ($Deploy) {
    $destination = Join-Path $ModsDir $mod
    if (Test-Path -LiteralPath $destination) {
        $old = Get-Item -LiteralPath $destination
        if (!$old.PSIsContainer -or ($old.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Unexpected deployment path $destination."
        }
        $legacy = @('gui','InventoryInspection.layout','artwork/Desert.png','artwork/Swamp.png') | Where-Object {
            Test-Path -LiteralPath (Join-Path $destination $_)
        }
        if ($legacy) {
            $parent = Split-Path -Parent (Resolve-Path -LiteralPath $ModsDir).ProviderPath
            $backup = Join-Path $parent ("NUE-backups/" + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $backup -Force | Out-Null
            Write-Host "Backing up legacy UI files to $backup"
            foreach ($item in $legacy) {
                Move-Item -LiteralPath (Join-Path $destination $item) -Destination $backup
            }
        }
    }
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    foreach ($asset in Get-ChildItem -LiteralPath $stage) {
        if ($asset.Name -eq 'Nue.Unified.dll') { continue }
        Copy-Item -LiteralPath $asset.FullName -Destination $destination -Recurse -Force
    }
    Copy-Item -LiteralPath $dll -Destination $destination -Force
    if ((Get-FileHash -LiteralPath $dll).Hash -ne (Get-FileHash -LiteralPath (Join-Path $destination 'Nue.Unified.dll')).Hash) {
        throw 'The deployed DLL does not match the local build.'
    }
    Write-Host "Deployed to: $destination"
}
