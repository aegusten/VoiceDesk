# Makes VoiceDesk a program you start with a click: a finished copy in bin\VoiceDesk and shortcuts to it.
# The copy is kept apart from the build of the project, so an open VoiceDesk never blocks a build.
# Run it again after the code has changed. It starts nothing and downloads nothing,
# and it only writes into bin\VoiceDesk and the shortcuts.
#
#   powershell -ExecutionPolicy Bypass -File install.ps1
#   powershell -ExecutionPolicy Bypass -File install.ps1 -ShortcutFolders D:\one,D:\two
param(
    # The folders that get a VoiceDesk shortcut. The desktop and the Start menu when nothing is given.
    [string[]]$ShortcutFolders = @([Environment]::GetFolderPath('Desktop'), [Environment]::GetFolderPath('Programs'))
)

$ErrorActionPreference = 'Stop'

# Ends the script with one plain line and nothing else.
function Stop-Install([string]$why) {
    Write-Host $why -ForegroundColor Red
    exit 1
}

$root = $PSScriptRoot
$app = Join-Path $root 'bin\VoiceDesk'
$fresh = "$app.new"

# Started with -File, a list comes in as one text with commas in it.
$ShortcutFolders = @($ShortcutFolders | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })

# Everything that can be told before the long part is told first.
if (Get-Process -Name VoiceDesk -ErrorAction SilentlyContinue) {
    Stop-Install 'VoiceDesk is open. Close it first (type quit in its bar), then run this again.'
}
foreach ($folder in $ShortcutFolders) {
    if (-not (Test-Path $folder -PathType Container)) { Stop-Install "The folder for the shortcut is not there: $folder" }
}

# VoiceDesk walks up from its own folder to the first folder that holds a "models" folder
# (Places.Home in the app). From bin\VoiceDesk that has to be this folder.
$found = $app
while ($found -and -not (Test-Path (Join-Path $found 'models') -PathType Container)) { $found = Split-Path $found -Parent }
if (-not $found) { Stop-Install "VoiceDesk would not find its models: there is no models folder in $root." }
if ($found -ne $root) { Stop-Install "VoiceDesk would take its models from $found\models and not from $root\models." }

# Packages are read from the cache on this PC only. One that is not there ends the build, it is not fetched.
$cache = ((dotnet nuget locals global-packages --list) -replace '^global-packages:\s*', '').TrimEnd('\')

# The new copy is made next to the old one and takes its place only when it is whole.
if (Test-Path $fresh) { Remove-Item $fresh -Recurse -Force }
dotnet publish (Join-Path $root 'src\VoiceDesk.App') -c Release -r win-x64 --self-contained false -o $fresh --source $cache --nologo -v q
if ($LASTEXITCODE -ne 0) { Stop-Install "The build failed (exit $LASTEXITCODE). The lines above say why. The copy in $app is as it was." }

# The speech model runs in native parts that have to lie next to the program, the one for the graphics card among them.
# Without them VoiceDesk starts, but it cannot hear.
foreach ($file in 'VoiceDesk.exe', 'runtimes\vulkan\win-x64\whisper.dll', 'runtimes\vulkan\win-x64\ggml-vulkan-whisper.dll') {
    if (-not (Test-Path (Join-Path $fresh $file))) { Stop-Install "The new copy is not whole: $file is missing. The copy in $app is as it was." }
}

if (Test-Path $app) { Remove-Item $app -Recurse -Force }
Rename-Item $fresh 'VoiceDesk'

$exe = Join-Path $app 'VoiceDesk.exe'
# The shortcut is made next to the program and then copied to its places. Windows' own shortcut
# maker cannot save into a folder whose name has letters outside the system's code page, and a
# desktop folder with a Russian name is such a folder.
$made = Join-Path $app 'VoiceDesk.lnk'
$link = (New-Object -ComObject WScript.Shell).CreateShortcut($made)
$link.TargetPath = $exe
$link.WorkingDirectory = $app
$link.Description = 'Talk to this PC and it does the work on the screen'
$link.Save()
foreach ($folder in $ShortcutFolders) {
    $place = Join-Path $folder 'VoiceDesk.lnk'
    Copy-Item -LiteralPath $made -Destination $place -Force
    "Shortcut: $place"
}

"VoiceDesk is ready: $exe"
if (-not (Test-Path (Join-Path $root 'models\ggml-large-v3-turbo.bin'))) {
    Write-Warning "The usual speech model is not in $root\models. Unless the settings name another one, VoiceDesk cannot hear."
}
'Start it with the VoiceDesk shortcut. It asks for administrator rights, so Windows shows its consent screen at every start. That is expected.'
'Then hold Caps Lock and speak, or type in the bar.'
