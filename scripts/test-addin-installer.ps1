$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$installer = Join-Path $repoRoot "install-addin.ps1"
$testRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("InventorAssemblyGen.InstallTest." + [guid]::NewGuid())

function Assert-True([bool]$condition, [string]$message) {
    if (-not $condition) {
        throw $message
    }
}

try {
    & powershell -NoProfile -ExecutionPolicy Bypass -File $installer -SourceRoot $repoRoot -DestinationRoot $testRoot -SkipBuild
    Assert-True ($LASTEXITCODE -eq 0) "Installer should complete successfully in a temporary destination."

    $bundleRoot = Join-Path $testRoot "ApplicationPlugins\InventorAssemblyGen.bundle"
    $contents = Join-Path $bundleRoot "Contents"
    $addinPath = Join-Path $testRoot "Inventor 2027\Addins\InventorAssemblyGen.addin"
    Assert-True (Test-Path -LiteralPath (Join-Path $bundleRoot "PackageContents.xml") -PathType Leaf) "Package manifest was not installed."
    Assert-True (Test-Path -LiteralPath (Join-Path $contents "InventorAssemblyGen.AddIn.dll") -PathType Leaf) "Add-in assembly was not installed."
    Assert-True (Test-Path -LiteralPath (Join-Path $contents "InventorAssemblyGen.Core.dll") -PathType Leaf) "Core assembly was not installed."
    Assert-True (Test-Path -LiteralPath $addinPath -PathType Leaf) "Inventor add-in registration file was not installed."
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $contents "Autodesk.Inventor.Interop.dll"))) "Inventor interop assembly must not be copied into bundle."

    [xml]$addin = Get-Content -LiteralPath $addinPath -Raw
    Assert-True ($addin.DocumentElement.GetAttribute("Type") -eq "Standard") "Inventor Add-In Manager requires a Standard add-in registration."
    $classId = $addin.SelectSingleNode("/Addin/ClassId").InnerText
    $clientId = $addin.SelectSingleNode("/Addin/ClientId").InnerText
    Assert-True ($classId -eq $clientId) "Inventor add-in ClassId and ClientId must match."
    $assemblyPath = $addin.SelectSingleNode("/Addin/Assembly").InnerText
    Assert-True ($addin.SelectSingleNode("/Addin/LoadBehavior").InnerText -eq "0") "The add-in must load when Inventor starts, not at the first document, so the MCP pipe exists with no document open."
    Assert-True ($addin.SelectSingleNode("/Addin/LoadAutomatically").InnerText -eq "1") "The add-in should be loaded each time Inventor starts."
    Assert-True (Test-Path -LiteralPath $assemblyPath -PathType Leaf) "Installed add-in registration points to a missing assembly."

    Write-Output "PASS: installer creates a complete user-local add-in installation."
}
finally {
    if (Test-Path -LiteralPath $testRoot) {
        Remove-Item -LiteralPath $testRoot -Recurse -Force
    }
}
