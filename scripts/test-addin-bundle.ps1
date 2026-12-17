$ErrorActionPreference = "Stop"

$verifier = Join-Path $PSScriptRoot "verify-addin-bundle.ps1"
$testRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("InventorAssemblyGen.BundleTest." + [guid]::NewGuid())
$bundleRoot = Join-Path $testRoot "InventorAssemblyGen.bundle"
$contents = Join-Path $bundleRoot "Contents"

function Assert-True([bool]$condition, [string]$message) {
    if (-not $condition) {
        throw $message
    }
}

try {
    New-Item -ItemType Directory -Path $contents -Force | Out-Null
    New-Item -ItemType File -Path (Join-Path $contents "InventorAssemblyGen.AddIn.dll") | Out-Null
    New-Item -ItemType File -Path (Join-Path $contents "InventorAssemblyGen.Core.dll") | Out-Null
    foreach ($name in @("InventorAssemblyGen.ScriptCompiler.dll", "Microsoft.CodeAnalysis.dll", "Microsoft.CodeAnalysis.CSharp.dll")) {
        New-Item -ItemType File -Path (Join-Path $contents $name) | Out-Null
    }
    Set-Content -LiteralPath (Join-Path $bundleRoot "PackageContents.xml") -Value @'
<?xml version="1.0" encoding="utf-8"?>
<PackageContents majorVersion="1" minorVersion="0" buildVersion="0">
  <Plugins>
    <Plugin GUID="{4A3B7C8D-1E2F-4A5B-9C6D-8E7F9A0B1C2D}" ClassName="PluginServer" IsSupported="true" />
  </Plugins>
</PackageContents>
'@
    Set-Content -LiteralPath (Join-Path $bundleRoot "InventorAssemblyGen.AddIn.Inventor.addin") -Value @'
<?xml version="1.0" encoding="utf-8"?>
<Addin Type="Standard">
  <ClassId>{4A3B7C8D-1E2F-4A5B-9C6D-8E7F9A0B1C2D}</ClassId>
  <ClientId>{4A3B7C8D-1E2F-4A5B-9C6D-8E7F9A0B1C2D}</ClientId>
  <Assembly>Contents\InventorAssemblyGen.AddIn.dll</Assembly>
</Addin>
'@

    & powershell -NoProfile -ExecutionPolicy Bypass -File $verifier -BundleRoot $bundleRoot
    Assert-True ($LASTEXITCODE -eq 0) "Expected a valid bundle to pass verification."

    $roslynDll = Join-Path $contents "Microsoft.CodeAnalysis.dll"
    Remove-Item -LiteralPath $roslynDll
    $previousErrorActionPreference = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    & powershell -NoProfile -ExecutionPolicy Bypass -File $verifier -BundleRoot $bundleRoot 2>$null
    $missingExitCode = $LASTEXITCODE
    $ErrorActionPreference = $previousErrorActionPreference
    New-Item -ItemType File -Path $roslynDll | Out-Null
    Assert-True ($missingExitCode -ne 0) "Expected a bundle missing Microsoft.CodeAnalysis.dll to fail verification."

    Set-Content -LiteralPath (Join-Path $bundleRoot "InventorAssemblyGen.AddIn.Inventor.addin") -Value @'
<?xml version="1.0" encoding="utf-8"?>
<Addin Type="Standard">
  <ClassId>{4A3B7C8D-1E2F-4A5B-9C6D-8E7F9A0B1C2D}</ClassId>
  <ClientId>{4A3B7C8D-1E2F-4A5B-9C6D-8E7F9A0B1C2D}</ClientId>
  <Assembly>..\outside.dll</Assembly>
</Addin>
'@

    $previousErrorActionPreference = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    & powershell -NoProfile -ExecutionPolicy Bypass -File $verifier -BundleRoot $bundleRoot 2>$null
    $ErrorActionPreference = $previousErrorActionPreference
    Assert-True ($LASTEXITCODE -ne 0) "Expected a bundle that references outside its root to fail verification."

    Write-Output "PASS: valid bundle accepted; missing compiler dependency and path outside bundle rejected."
}
finally {
    if (Test-Path -LiteralPath $testRoot) {
        Remove-Item -LiteralPath $testRoot -Recurse -Force
    }
}
