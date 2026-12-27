$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path -LiteralPath $compiler)) {
    throw '.NET Framework C# compiler was not found.'
}

$sources = @('Program.cs', 'MarketClient.cs', 'MonitorState.cs', 'MonitorForm.cs',
    'LoginSessionStore.cs', 'AutoDLLoginForm.cs', 'RentalForms.cs', 'RentalSettings.cs') |
    ForEach-Object { Join-Path $PSScriptRoot $_ }
$core = Join-Path $PSScriptRoot 'Microsoft.Web.WebView2.Core.dll'
$forms = Join-Path $PSScriptRoot 'Microsoft.Web.WebView2.WinForms.dll'
$loader = Join-Path $PSScriptRoot 'WebView2Loader.dll'
$preset = Join-Path (Split-Path -Parent $PSScriptRoot) 'shared\rental-preset.js'
$settings = Join-Path (Split-Path -Parent $PSScriptRoot) 'shared\rental-settings.html'
if ((-not (Test-Path -LiteralPath $core)) -or (-not (Test-Path -LiteralPath $forms)) -or (-not (Test-Path -LiteralPath $loader))) {
    & (Join-Path $PSScriptRoot 'fetch-webview2.ps1')
}
$output = Join-Path $PSScriptRoot 'AutoDLMonitor.exe'
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 `
    /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll `
    /reference:System.Net.Http.dll /reference:System.Web.Extensions.dll /reference:System.Security.dll `
    "/reference:$core" "/reference:$forms" "/resource:$preset,AutoDLMonitor.RentalPreset.js" `
    "/resource:$settings,AutoDLMonitor.RentalSettings.html" "/out:$output" $sources
if ($LASTEXITCODE -ne 0) {
    throw "C# compilation failed ($LASTEXITCODE)."
}
Write-Output $output
