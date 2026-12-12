# Run from the project root: powershell -File Branding/tools/make_intro.ps1
param([string]$Ffmpeg)
$ErrorActionPreference = 'Stop'
if (-not $Ffmpeg) {
    $ffmpegCommand = Get-Command ffmpeg -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($ffmpegCommand) { $Ffmpeg = $ffmpegCommand.Source }
    if (-not $Ffmpeg) {
        $Ffmpeg = Join-Path $env:LOCALAPPDATA 'Microsoft/WinGet/Packages/Gyan.FFmpeg_Microsoft.Winget.Source_8wekyb3d8bbwe/ffmpeg-9.0.2-full_build/bin/ffmpeg.exe'
    }
}
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
Push-Location -LiteralPath $projectRoot
try {
    # Review the original studio logo before overlaying the product titles.
    & $Ffmpeg -y -ss 5.5 -i Assets/mecu-intro.mp4 -frames:v 1 Branding/tools/source-5.5.png
    if ($LASTEXITCODE -ne 0) { throw 'Could not extract the source frame.' }
    # Render to a temporary file so a failed run preserves intro-app.mp4.
    & $Ffmpeg -y -i Assets/mecu-intro.mp4 -loop 1 -t 7 -i Branding/tools/intro-text.png -filter_complex '[1:v]format=rgba,fade=t=in:st=5.5:d=0.6:alpha=1[t];[0:v][t]overlay=0:0:shortest=1,format=yuv420p' -c:v libx264 -crf 18 -preset slow -an -t 7 -movflags +faststart Branding/tools/intro-render.mp4
    if ($LASTEXITCODE -ne 0) { throw 'Intro render failed; intro-app.mp4 was preserved.' }
    Move-Item -LiteralPath Branding/tools/intro-render.mp4 -Destination Branding/intro-app.mp4 -Force
    & $Ffmpeg -y -ss 6.0 -i Branding/intro-app.mp4 -frames:v 1 Branding/tools/intro-6.0.png
    if ($LASTEXITCODE -ne 0) { throw 'Could not extract the 6.0 s review frame.' }
    & $Ffmpeg -y -ss 6.9 -i Branding/intro-app.mp4 -frames:v 1 Branding/tools/intro-6.9.png
    if ($LASTEXITCODE -ne 0) { throw 'Could not extract the 6.9 s review frame.' }
    Write-Host 'Intro generated. Review Branding/tools/intro-6.0.png and intro-6.9.png.'
} finally {
    Pop-Location
}
