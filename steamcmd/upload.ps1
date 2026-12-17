param(
    [string]$Username = "YOUR_STEAM_USERNAME",
    [string]$SteamCmd = "steamcmd"
)

$VdfPath = Join-Path $PSScriptRoot "nue.vdf"
& $SteamCmd +login $Username +workshop_build_item $VdfPath +quit
