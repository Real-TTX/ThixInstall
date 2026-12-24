# Packs apps on the real start page, downloads the program and lets it install everything, as a visitor would. ONLY for a throwaway Windows
# (.github/workflows/real-msi.yml): it installs for real. A second start of the same program must find everything installed.
param([string]$Cloud = 'https://install.matcloud.info', [string[]]$Keys = @('vlc', 'sumatrapdf', 'firefox', '7zip', 'matlauncher', 'matdo', 'thixpdf', 'thixshot', 'mattalk'), [string]$Out = 'package-test')
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'Only on a throwaway GitHub runner.' }
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$problems = [System.Collections.Generic.List[string]]::new()

function Save-Screen([string]$name) {
    Add-Type -AssemblyName System.Drawing, System.Windows.Forms
    $area = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bitmap = [System.Drawing.Bitmap]::new($area.Width, $area.Height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try { $graphics.CopyFromScreen($area.Location, [System.Drawing.Point]::Empty, $area.Size); $bitmap.Save("$Out/$name.png") } catch { Write-Host "no picture: $_" }
    $graphics.Dispose(); $bitmap.Dispose()
}

function Get-Ends { @(Get-ChildItem "$env:LOCALAPPDATA/ThixInstall/logs", "$env:APPDATA/ThixInstall/logs" -Filter *.log -ErrorAction SilentlyContinue | Get-Content | Where-Object { $_ -match 'Bundle step ".*" ended: ' }) }

# the form as a browser sends it: every default of the page, and the picked apps
$page = Invoke-WebRequest "$Cloud/?os=windows" -SessionVariable session
$form = [System.Collections.Generic.List[string]]::new()
function Add-Field([string]$name, [string]$value) { $form.Add([uri]::EscapeDataString($name) + '=' + [uri]::EscapeDataString($value)) }
foreach ($input in [regex]::Matches($page.Content, '<input\b[^>]*>')) {
    $tag = $input.Value
    if ($tag -notmatch 'name="([^"]+)"') { continue }
    $name = $Matches[1]
    if ($name -in 'PackageIds', 'ScriptIds') { continue }
    if ($tag -match 'type="(checkbox|radio)"' -and $tag -notmatch '\schecked') { continue }
    Add-Field $name $(if ($tag -match 'value="([^"]*)"') { [System.Net.WebUtility]::HtmlDecode($Matches[1]) } else { '' })
}
foreach ($key in $Keys) {
    if ($page.Content -notmatch "data-item=`"p(\d+)`" data-key=`"$key`"") { throw "$key is not on the page" }
    Add-Field 'PackageIds' $Matches[1]
}
$answer = Invoke-RestMethod "$Cloud/?os=windows" -Method Post -WebSession $session -Headers @{ Accept = 'application/json' } -ContentType 'application/x-www-form-urlencoded' -Body ($form -join '&')
$download = $answer.downloads | Where-Object platform -eq 'win-x64'
$url = if ($download.url -like 'http*') { $download.url } else { $Cloud + $download.url }
$file = Invoke-WebRequest $url -OutFile "$env:RUNNER_TEMP/package.exe" -PassThru
$name = if ("$($file.Headers.'Content-Disposition')" -match 'filename="?([^";]+)"?') { $Matches[1] } else { 'ThixInstall.exe' }
$program = Join-Path $env:RUNNER_TEMP $name
Move-Item "$env:RUNNER_TEMP/package.exe" $program -Force
Write-Host "$name, $([math]::Round((Get-Item $program).Length / 1MB)) MB, version $((Get-Item $program).VersionInfo.ProductVersion)"

function Invoke-Package([string]$label, [int]$minutes) {
    $before = (Get-Ends).Count
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $process = Start-Process $program -PassThru
    $shot = 0
    while ($true) {
        Start-Sleep 3
        $ends = @(Get-Ends | Select-Object -Skip $before)
        if ($ends.Count -ge $Keys.Count) { break }
        if ($process.HasExited) { $problems.Add("${label}: the program ended early ($($process.ExitCode))"); break }
        if ($watch.Elapsed.TotalMinutes -gt $minutes) { $problems.Add("${label}: only $($ends.Count) of $($Keys.Count) steps after $minutes minutes"); break }
        if ($shot -lt 4 -and $watch.Elapsed.TotalSeconds -gt 8 + 30 * $shot) { Save-Screen "$label-running-$shot"; $shot++ }
    }
    Start-Sleep 4
    Save-Screen "$label-done"
    Write-Host "== $label, $([int]$watch.Elapsed.TotalSeconds) s"
    $ends | ForEach-Object { Write-Host "  $_"; if ($_ -notmatch 'ended: Succeeded') { $problems.Add("${label}: $_") } }
    if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force }
    , $ends
}

$null = Invoke-Package 'first' 18

# what Windows itself says
$listed = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue | Where-Object DisplayName
foreach ($pattern in 'VLC', 'SumatraPDF', 'Firefox', '7-Zip', 'MatLauncher', 'MatDo', 'ThixPdf', 'ThixShot', 'MatTalk') {
    $found = $listed | Where-Object DisplayName -like "*$pattern*" | Select-Object -First 1
    if ($found) { Write-Host "  Windows lists $($found.DisplayName) $($found.DisplayVersion)" } else { $problems.Add("Windows does not list $pattern") }
}
Write-Host '== desktop'; Get-ChildItem ([Environment]::GetFolderPath('Desktop')), ([Environment]::GetFolderPath('CommonDesktopDirectory')) -Filter *.lnk | ForEach-Object { Write-Host "  $($_.Name)" }
Write-Host '== autostart'; (Get-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue).Property | ForEach-Object { Write-Host "  $_" }
Write-Host '== running'; Get-Process | Where-Object Name -match '^(Mat|Thix)' | ForEach-Object { Write-Host "  $($_.Name)" }

$again = Invoke-Package 'second' 4
$again | Where-Object { $_ -notmatch 'Bereits installiert|Already installed' } | ForEach-Object { $problems.Add("second: installed again: $_") }

Get-ChildItem "$env:LOCALAPPDATA/ThixInstall/logs", "$env:APPDATA/ThixInstall/logs" -Filter *.log -ErrorAction SilentlyContinue | Copy-Item -Destination $Out
if ($problems.Count) { $problems | ForEach-Object { Write-Host "::error::$_" }; exit 1 }
Write-Host 'All good.'
