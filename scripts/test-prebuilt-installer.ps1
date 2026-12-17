$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$installer = Join-Path $repoRoot "scripts\install-prebuilt-bundle.ps1"
$testRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("InventorAssemblyGen.PrebuiltTest." + [guid]::NewGuid())
$packageRoot = Join-Path $testRoot "package"
$destinationRoot = Join-Path $testRoot "installed\Autodesk"
$bundleRoot = Join-Path $packageRoot "ApplicationPlugins\InventorAssemblyGen.bundle"
$contents = Join-Path $bundleRoot "Contents"
$sourceAddin = Join-Path $packageRoot "Inventor 2027\Addins\InventorAssemblyGen.addin"

function Assert-True([bool]$condition, [string]$message) {
    if (-not $condition) {
        throw $message
    }
}

try {
    New-Item -ItemType Directory -Path $contents -Force | Out-Null
    New-Item -ItemType Directory -Path (Split-Path -Parent $sourceAddin) -Force | Out-Null
    New-Item -ItemType File -Path (Join-Path $contents "InventorAssemblyGen.AddIn.dll") | Out-Null
    New-Item -ItemType File -Path (Join-Path $contents "InventorAssemblyGen.Core.dll") | Out-Null
    Set-Content -LiteralPath (Join-Path $bundleRoot "PackageContents.xml") -Value @'
<?xml version="1.0" encoding="utf-8"?>
<PackageContents majorVersion="1" minorVersion="0" buildVersion="0">
  <Plugins>
    <Plugin GUID="{4A3B7C8D-1E2F-4A5B-9C6D-8E7F9A0B1C2D}" ClassName="PluginServer" IsSupported="true" />
  </Plugins>
</PackageContents>
'@
    Set-Content -LiteralPath $sourceAddin -Value @'
<?xml version="1.0" encoding="utf-8"?>
<Addin Type="Standard">
  <ClassId>{4A3B7C8D-1E2F-4A5B-9C6D-8E7F9A0B1C2D}</ClassId>
  <ClientId>{4A3B7C8D-1E2F-4A5B-9C6D-8E7F9A0B1C2D}</ClientId>
  <Assembly>Contents\InventorAssemblyGen.AddIn.dll</Assembly>
  <LoadOnStartUp>1</LoadOnStartUp>
  <LoadBehavior>1</LoadBehavior>
</Addin>
'@

    & powershell -NoProfile -ExecutionPolicy Bypass -File $installer -PackageRoot $packageRoot -DestinationRoot $destinationRoot
    Assert-True ($LASTEXITCODE -eq 0) "Prebuilt installer should install into a temporary Autodesk destination."

    $installedBundle = Join-Path $destinationRoot "ApplicationPlugins\InventorAssemblyGen.bundle"
    $installedAddin = Join-Path $destinationRoot "Inventor 2027\Addins\InventorAssemblyGen.addin"
    $installedAssembly = Join-Path $installedBundle "Contents\InventorAssemblyGen.AddIn.dll"
    Assert-True (Test-Path -LiteralPath $installedAssembly -PathType Leaf) "Add-in assembly was not installed."

    [xml]$registration = Get-Content -LiteralPath $installedAddin -Raw
    Assert-True ($registration.DocumentElement.GetAttribute("Type") -eq "Standard") "Installed registration must use Inventor's Standard add-in format."
    Assert-True ($registration.SelectSingleNode("/Addin/ClassId").InnerText -eq $registration.SelectSingleNode("/Addin/ClientId").InnerText) "Installed ClassId and ClientId must match."
    Assert-True ($registration.SelectSingleNode("/Addin/LoadBehavior").InnerText -eq "1") "Installed add-in should load automatically."
    Assert-True ($registration.SelectSingleNode("/Addin/LoadOnStartUp").InnerText -eq "1") "Installed add-in should load when Inventor starts."
    $registeredAssembly = $registration.SelectSingleNode("/Addin/Assembly").InnerText
    Assert-True ([System.IO.Path]::GetFullPath($registeredAssembly) -eq [System.IO.Path]::GetFullPath($installedAssembly)) "Installed registration must point to the installed bundle, not the package source."
    Assert-True (Test-Path -LiteralPath $registeredAssembly -PathType Leaf) "Installed registration points to a missing assembly."

    Write-Output "PASS: prebuilt installer relocates the Autodesk registration to its installation destination."
}
finally {
    if (Test-Path -LiteralPath $testRoot) {
        Remove-Item -LiteralPath $testRoot -Recurse -Force
    }
}
