# 一键把 poster.html 重新渲染成 PDF（Edge 无头模式）
# 用法：powershell -ExecutionPolicy Bypass -File poster\render.ps1

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$html = Join-Path $here 'poster.html'
$pdf  = Join-Path $here 'poster.pdf'
$png  = Join-Path $here 'poster_preview.png'
$prof = Join-Path $here '_edge_profile'

$edgeCandidates = @(
    "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe",
    "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe",
    "$env:ProgramFiles\Google\Chrome\Application\chrome.exe",
    "${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe"
)
$browser = $edgeCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $browser) { Write-Error '没有找到 Edge 或 Chrome'; exit 1 }

$url = ([System.Uri]::new($html)).AbsoluteUri
New-Item -ItemType Directory -Force -Path $prof | Out-Null
if (Test-Path $pdf) { Remove-Item $pdf -Force }

$args1 = @('--headless=new','--disable-gpu','--no-sandbox',"--user-data-dir=$prof",
           '--no-pdf-header-footer', "--print-to-pdf=$pdf", $url)
Start-Process -FilePath $browser -ArgumentList $args1 -Wait -WindowStyle Hidden

if (-not (Test-Path $pdf)) { Write-Error 'PDF 生成失败'; exit 1 }
Write-Host "已生成: $pdf ($([math]::Round((Get-Item $pdf).Length/1MB,2)) MB)"

# 顺便更新整页预览图
if (Test-Path $png) { Remove-Item $png -Force }
$args2 = @('--headless=new','--disable-gpu','--no-sandbox',"--user-data-dir=$prof",
           '--hide-scrollbars','--force-device-scale-factor=0.5','--window-size=3046,6825',
           "--screenshot=$png", $url)
Start-Process -FilePath $browser -ArgumentList $args2 -Wait -WindowStyle Hidden
if (Test-Path $png) { Write-Host "预览图: $png" }
