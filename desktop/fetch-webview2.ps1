$ErrorActionPreference = 'Stop'
$version = '1.0.4402.50'
$checksum = 'CE932A5FC2E49A050839434EEC3D31F8FF0B7CB8E2FFCC79CB541B256F4B1F2B'
$url = "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$version/microsoft.web.webview2.$version.nupkg"
$package = Join-Path ([IO.Path]::GetTempPath()) ("autodl-webview2-" + [Guid]::NewGuid().ToString('N') + '.nupkg')
$files = @{
    'lib/net462/Microsoft.Web.WebView2.Core.dll' = 'Microsoft.Web.WebView2.Core.dll'
    'lib/net462/Microsoft.Web.WebView2.WinForms.dll' = 'Microsoft.Web.WebView2.WinForms.dll'
    'runtimes/win-x64/native/WebView2Loader.dll' = 'WebView2Loader.dll'
}

try {
    Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $package
    if ((Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ne $checksum) {
        throw 'WebView2 SDK checksum mismatch.'
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($package)
    try {
        foreach ($name in $files.Keys) {
            $entry = $zip.GetEntry($name)
            if ($null -eq $entry) { throw "Missing WebView2 SDK file $name" }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $PSScriptRoot $files[$name]), $true)
        }
    }
    finally { $zip.Dispose() }
}
finally {
    if (Test-Path -LiteralPath $package) { Remove-Item -LiteralPath $package -Force }
}
