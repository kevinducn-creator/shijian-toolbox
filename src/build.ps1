param([switch]$Verify, [switch]$VerifyTransfer)
$ErrorActionPreference = 'Stop'

$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path -LiteralPath $framework)) {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
}
$compiler = Join-Path $framework 'csc.exe'
$project = Split-Path $PSScriptRoot -Parent
$target = Join-Path $project '拾简工具箱.exe'
$vendor = Join-Path $PSScriptRoot 'vendor'
$metadata = Join-Path $env:WINDIR 'System32\WinMetadata'
if (-not [Environment]::Is64BitProcess -and [Environment]::Is64BitOperatingSystem) {
    $metadata = Join-Path $env:WINDIR 'Sysnative\WinMetadata'
}

$options = @(
    '/nologo', '/optimize+', '/platform:anycpu', '/codepage:65001'
    "/win32manifest:$PSScriptRoot\app.manifest"
    "/win32icon:$PSScriptRoot\toolbox.ico"
    "/resource:$PSScriptRoot\phone.html,phone.html"
    "/resource:$PSScriptRoot\parcel.html,parcel.html"
    "/reference:$vendor\zxing.dll"
    "/reference:$vendor\ExcelDataReader.dll"
    "/reference:PdfLib=$vendor\PdfSharp-gdi.dll"
)
$references = @(
    'System', 'System.Core', 'System.Drawing', 'System.Windows.Forms'
    'System.Xml', 'System.Xml.Linq', 'System.Runtime.Serialization'
    'System.IO.Compression', 'System.IO.Compression.FileSystem'
    'System.Runtime', 'System.Runtime.InteropServices.WindowsRuntime'
    'System.Runtime.WindowsRuntime', 'System.ObjectModel', 'System.Data', 'netstandard'
)
foreach ($name in $references) { $options += "/reference:$framework\$name.dll" }
foreach ($name in @('Foundation','Storage','Graphics','Media','Globalization','Data','UI')) {
    $options += "/reference:$metadata\Windows.$name.winmd"
}
foreach ($item in (Get-ChildItem -LiteralPath $vendor -File)) {
    $options += "/resource:$($item.FullName),$($item.Name)"
}
$source = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File | ForEach-Object FullName)
if ($Verify -or $VerifyTransfer) {
    $tests = Join-Path $project 'tests'
    $testBinary = Join-Path ([IO.Path]::GetTempPath()) ('shijian-verify-' + [Guid]::NewGuid().ToString('N') + '.exe')
    $source += @(Get-ChildItem -LiteralPath $tests -Filter '*.cs' -File | ForEach-Object FullName)
    $options += @('/target:exe', '/main:Verify', '/define:TEST', "/out:$testBinary")
    try {
        & $compiler @options @source
        if ($LASTEXITCODE -ne 0) { throw '测试程序编译失败。' }
        if ($Verify) {
            & $testBinary
            if ($LASTEXITCODE -ne 0) { throw '本机功能检查失败。' }
        }
        if ($VerifyTransfer) {
            & $testBinary --transfer-only
            if ($LASTEXITCODE -ne 0) { throw '回环传输检查失败。' }
        }
    } finally {
        if (Test-Path -LiteralPath $testBinary) { Remove-Item -LiteralPath $testBinary }
    }
    return
}

$options += @('/target:winexe', "/out:$target")
& $compiler @options @source
if ($LASTEXITCODE -ne 0) { throw '编译失败。' }
Get-Item -LiteralPath $target | Select-Object FullName,Length