param(
    [ValidateSet('core', 'public', 'ui', 'login', 'login-page', 'rental')]
    [string]$Mode = 'core',
    [string]$PreviewPath
)

$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sources = @('MarketClient.cs', 'MonitorState.cs', 'MonitorForm.cs',
    'LoginSessionStore.cs', 'AutoDLLoginForm.cs', 'RentalForms.cs', 'RentalSettings.cs') |
    ForEach-Object { Join-Path $project $_ }
$sources += Join-Path $PSScriptRoot 'Verification.cs'
$core = Join-Path $project 'Microsoft.Web.WebView2.Core.dll'
$forms = Join-Path $project 'Microsoft.Web.WebView2.WinForms.dll'
$loader = Join-Path $project 'WebView2Loader.dll'
$preset = Join-Path (Split-Path -Parent $project) 'shared\rental-preset.js'
$settings = Join-Path (Split-Path -Parent $project) 'shared\rental-settings.html'
if ((-not (Test-Path -LiteralPath $core)) -or (-not (Test-Path -LiteralPath $forms)) -or (-not (Test-Path -LiteralPath $loader))) {
    & (Join-Path $project 'fetch-webview2.ps1')
}
$output = Join-Path $project ('AutoDLVerify-' + [Guid]::NewGuid().ToString('N') + '.exe')

try {
    & $compiler /nologo /target:exe /platform:x64 /main:AutoDLMonitor.Verification /codepage:65001 `
        /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll `
        /reference:System.Net.Http.dll /reference:System.Web.Extensions.dll /reference:System.Security.dll `
        "/reference:$core" "/reference:$forms" "/resource:$preset,AutoDLMonitor.RentalPreset.js" `
        "/resource:$settings,AutoDLMonitor.RentalSettings.html" "/out:$output" $sources
    if ($LASTEXITCODE -ne 0) {
        throw 'Verification compilation failed.'
    }

    switch ($Mode) {
        'public' { & $output --public }
        'ui' {
            if ($PreviewPath) { & $output --ui $PreviewPath }
            else { & $output --ui }
        }
        'login' { & $output --login }
        'rental' { & $output --rental }
        'login-page' {
            if ($PreviewPath) { & $output --login-page $PreviewPath }
            else { & $output --login-page }
        }
        default { & $output }
    }
    if ($LASTEXITCODE -ne 0) {
        throw "Verification failed ($LASTEXITCODE)."
    }
}
finally {
    if (Test-Path -LiteralPath $output) {
        Remove-Item -LiteralPath $output -Force
    }
}
