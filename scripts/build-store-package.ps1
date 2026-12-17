param(
    [string]$PublisherName = "",
    [string]$PublisherUrl = "",
    [string]$PublisherEmail = "",
    [string]$Version = "1.0.0"
)

# Builds dist\InventorAssemblyGen.AppStore.zip for the Autodesk App Store (Design and Make Marketplace) submission.
# Input: the bundle that scripts\build-dist.ps1 put in dist\Autodesk\ApplicationPlugins (run that first).
# The store package is the add-in bundle only: no MCP server, no Claude config, no connector-settings.json, so
# auto-approve is off. Autodesk wraps it in its own installer, which loads the add-in from the bundle's
# PackageContents.xml (ApplicationPackage schema) instead of the per-user Addins registration used locally.
#
# NOT YET VERIFIED IN INVENTOR: the RuntimeRequirements SeriesMin/SeriesMax value "Inv2027" and loading through
# ComponentEntry. Before submitting, install the unzipped bundle into %APPDATA%\Autodesk\ApplicationPlugins with
# NO InventorAssemblyGen.addin in %APPDATA%\Autodesk\Inventor 2027\Addins, start Inventor 2027, and check that
# the add-in loads exactly once (Add-In Manager, Assembly Generator ribbon tab).

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

# Fixed for the life of the product: the store uses them to recognise upgrades.
$productCode = "{B7E2C4A1-5D3F-4E8B-9A16-2C7D0F4E8B31}"
$upgradeCode = "{E3A9F6D2-8B41-47C5-A0D7-6F1B2E9C4D58}"

function Escape([string]$s) { [System.Security.SecurityElement]::Escape($s) }

$staging = $null
try {
    $repoRoot = Split-Path -Parent $PSScriptRoot
    $dist = Join-Path $repoRoot "dist"
    $sourceBundle = Join-Path $dist "Autodesk\ApplicationPlugins\InventorAssemblyGen.bundle"
    if (-not (Test-Path -LiteralPath (Join-Path $sourceBundle "Contents\InventorAssemblyGen.AddIn.dll") -PathType Leaf)) {
        throw "Built bundle not found in $sourceBundle. Run scripts\build-dist.ps1 first."
    }
    $help = "Contents/Help/InventorAssemblyGen-Help.html"
    if (-not (Test-Path -LiteralPath (Join-Path $sourceBundle $help.Replace('/', '\')) -PathType Leaf)) {
        throw "Help file missing from the bundle: $help"
    }
    if (-not $PublisherName -or -not $PublisherEmail) {
        Write-Warning "PublisherName and PublisherEmail are empty: fill them in (or edit PackageContents.xml) before submitting."
    }

    $staging = Join-Path ([System.IO.Path]::GetTempPath()) ("InventorAssemblyGen.store." + [guid]::NewGuid())
    $bundle = Join-Path $staging "InventorAssemblyGen.bundle"
    New-Item -ItemType Directory -Path $staging | Out-Null
    Copy-Item -LiteralPath $sourceBundle -Destination $bundle -Recurse -Force

    $description = "Turns a text description into Inventor parts and assemblies with an AI model, and connects AI assistants to Inventor through MCP."
    $manifest = @"
<?xml version="1.0" encoding="utf-8"?>
<ApplicationPackage SchemaVersion="1.0" AutodeskProduct="Inventor" ProductType="Application"
                    Name="Inventor Assembly Generator" Description="$(Escape $description)"
                    AppVersion="$Version" FriendlyVersion="$Version" Author="$(Escape $PublisherName)"
                    ProductCode="$productCode" UpgradeCode="$upgradeCode"
                    HelpFile="./$help" SupportedLocales="Enu">
  <CompanyDetails Name="$(Escape $PublisherName)" Url="$(Escape $PublisherUrl)" Email="$(Escape $PublisherEmail)" />
  <Components Description="Inventor 2027">
    <RuntimeRequirements OS="Win64" Platform="Inventor" SeriesMin="Inv2027" SeriesMax="Inv2027" SupportPath="./Contents/" />
    <ComponentEntry AppName="InventorAssemblyGen" Version="$Version" ModuleName="./InventorAssemblyGen.AddIn.Inventor.addin"
                    AppDescription="$(Escape $description)" />
  </Components>
</ApplicationPackage>
"@
    [xml]$check = $manifest  # must be well-formed
    [System.IO.File]::WriteAllText((Join-Path $bundle "PackageContents.xml"), $manifest, (New-Object System.Text.UTF8Encoding($true)))

    $addin = Join-Path $bundle "InventorAssemblyGen.AddIn.Inventor.addin"
    [xml]$registration = Get-Content -LiteralPath $addin -Raw
    $assembly = $registration.SelectSingleNode("/Addin/Assembly").InnerText
    if ([System.IO.Path]::IsPathRooted($assembly) -or -not (Test-Path -LiteralPath (Join-Path $bundle $assembly) -PathType Leaf)) {
        throw "Bundle .addin must point to a DLL inside the bundle; found '$assembly'."
    }

    $zip = Join-Path $dist "InventorAssemblyGen.AppStore.zip"
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
    # Entry names with forward slashes (ZipFile.CreateFromDirectory on Windows PowerShell writes backslashes).
    $archive = [System.IO.Compression.ZipFile]::Open($zip, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        $rootLength = ([System.IO.Path]::GetFullPath($staging).TrimEnd('\')).Length + 1
        Get-ChildItem -LiteralPath $staging -Recurse -File | Sort-Object FullName | ForEach-Object {
            $entry = $_.FullName.Substring($rootLength).Replace('\', '/')
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $archive, $_.FullName, $entry, [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    }
    finally {
        $archive.Dispose()
    }
    Write-Output "Store package: $zip"
}
catch {
    [Console]::Error.WriteLine("build-store-package failed: $($_.Exception.Message)")
    exit 1
}
finally {
    if ($staging -and (Test-Path -LiteralPath $staging)) {
        Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
    }
}
