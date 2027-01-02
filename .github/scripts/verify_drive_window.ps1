# Run in the same PowerShell scope as desktop/build.ps1. The checks use a
# separate entry point and are never included in the published executables.
$checks = Join-Path $outDir 'DriveWindowTests.exe'
foreach ($testSource in @(
  (Join-Path $desktopRoot 'tests\DriveWindow.cs'),
  (Join-Path $PSScriptRoot 'verify_takeout_window.cs')
)) {
  & $compilerExe /nologo /target:exe /platform:x64 /optimize+ /utf8output /langversion:latest /deterministic /main:InhousePhotos.ImportWindow `
    "/resource:$fontPack,DriveWindowTests.g.resources" "/resource:$brandPath,InhousePhotos.brand.xaml" `
    "/out:$checks" "/reference:$qrDll" `
    /reference:System.dll /reference:System.Core.dll /reference:System.Web.Extensions.dll `
    /reference:System.Runtime.Serialization.dll /reference:System.Net.Http.dll /reference:System.Xml.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll `
    /reference:System.Management.dll /reference:System.Security.dll /reference:System.Xaml.dll `
    /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:Microsoft.CSharp.dll `
    "/reference:$wpf\PresentationFramework.dll" "/reference:$wpf\PresentationCore.dll" "/reference:$wpf\WindowsBase.dll" `
    $sources $testSource
  if ($LASTEXITCODE) { throw 'Drive window test compilation failed' }
  & $checks
  if ($LASTEXITCODE) { throw 'Drive window tests failed' }
}
