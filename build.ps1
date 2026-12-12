# Windows x64, Windows PowerShell 5.1 or PowerShell 7.
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler)) {
    throw 'The .NET Framework 4.x x64 compiler was not found.'
}

$cache = Join-Path $PSScriptRoot '.cache'
$output = Join-Path $PSScriptRoot 'dist'
$licenses = Join-Path $output 'licenses'
New-Item -ItemType Directory -Force -Path $cache, $licenses | Out-Null

# A wheel is a ZIP archive. Only extract PDFium and its third-party notices.
$archive = Join-Path $cache 'pypdfium2-5.13.0-win64.whl'
$url = 'https://files.pythonhosted.org/packages/5d/99/a37b6b902457569468ed5908c94e56cb6c4032541f02cf89f723d42a9148/pypdfium2-5.13.0-py3-none-win_amd64.whl'
$expected = '47dcca2a8d507b5fd24f94c3c9d48fb379430f097bc20f01beff6c963ffbcedb'
if (!(Test-Path -LiteralPath $archive) -or (Get-FileHash -LiteralPath $archive).Hash -ne $expected) {
    Write-Host 'Downloading PDFium for Windows x64...'
    Invoke-WebRequest -Uri $url -OutFile $archive -UseBasicParsing
}
if ((Get-FileHash -LiteralPath $archive).Hash -ne $expected) {
    throw 'Unexpected package SHA-256. Build stopped.'
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($archive)
try {
    $dll = $zip.GetEntry('pypdfium2_raw/pdfium.dll')
    $notices = @($zip.Entries | Where-Object {
        $_.FullName -like '*/licenses/data/windows_x64/BUILD_LICENSES/*' -and $_.Name
    })
    if (!$dll -or !$notices.Count) { throw 'PDFium or license files missing from package.' }
    [IO.Compression.ZipFileExtensions]::ExtractToFile($dll, (Join-Path $output 'pdfium.dll'), $true)
    foreach ($entry in $notices) {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $licenses $entry.Name), $true)
    }
}
finally {
    $zip.Dispose()
}

$exe = Join-Path $output 'PdfBatchUnlock.exe'
$source = Join-Path $PSScriptRoot 'PdfBatchUnlock.cs'
& $compiler /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ "/out:$exe" $source
if ($LASTEXITCODE -ne 0) { throw 'C# compilation failed.' }
Write-Host "Built $exe"
