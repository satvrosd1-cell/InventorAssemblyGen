$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$testRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("InventorAssemblyGen.LauncherTest." + [guid]::NewGuid())
$fixtureRoot = Join-Path $testRoot "installer source with spaces"
$sourceRoot = $fixtureRoot
$fakePath = Join-Path $testRoot "fake tools"
$destinationRoot = Join-Path $testRoot "user profile"
$buildOutput = Join-Path $sourceRoot "InventorAssemblyGen.AddIn\bin\Release\net10.0-windows"
$previousAppData = $env:APPDATA
$previousPath = $env:PATH

function Assert-True([bool]$condition, [string]$message) {
    if (-not $condition) {
        throw $message
    }
}

try {
    New-Item -ItemType Directory -Path $buildOutput -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $sourceRoot "InventorAssemblyGen.AddIn") -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $sourceRoot "scripts") -Force | Out-Null
    New-Item -ItemType Directory -Path $fakePath -Force | Out-Null
    New-Item -ItemType File -Path (Join-Path $sourceRoot "InventorAssemblyGen.AddIn\InventorAssemblyGen.AddIn.csproj") | Out-Null
    New-Item -ItemType File -Path (Join-Path $buildOutput "InventorAssemblyGen.AddIn.dll") | Out-Null
    New-Item -ItemType File -Path (Join-Path $buildOutput "InventorAssemblyGen.Core.dll") | Out-Null
    Copy-Item -LiteralPath (Join-Path $repoRoot "install-addin.bat") -Destination $fixtureRoot
    Copy-Item -LiteralPath (Join-Path $repoRoot "install-addin.ps1") -Destination $sourceRoot
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "verify-addin-bundle.ps1") -Destination (Join-Path $sourceRoot "scripts")
    Copy-Item -LiteralPath (Join-Path $repoRoot "InventorAssemblyGen.AddIn\PackageContents.xml") -Destination (Join-Path $sourceRoot "InventorAssemblyGen.AddIn")
    Copy-Item -LiteralPath (Join-Path $repoRoot "InventorAssemblyGen.AddIn\InventorAssemblyGen.AddIn.Inventor.addin") -Destination (Join-Path $sourceRoot "InventorAssemblyGen.AddIn")
    Set-Content -LiteralPath (Join-Path $fakePath "dotnet.cmd") -Value "@echo off`r`nexit /b 0"

    $env:APPDATA = $destinationRoot
    $env:PATH = "$fakePath;$previousPath"
    $launcherPath = Join-Path $fixtureRoot "install-addin.bat"
    $stdoutPath = Join-Path $testRoot "launcher.stdout.txt"
    $stderrPath = Join-Path $testRoot "launcher.stderr.txt"
    $process = Start-Process -FilePath $env:ComSpec -ArgumentList @("/d", "/c", "`"$launcherPath`" < nul") -Wait -PassThru -NoNewWindow -RedirectStandardOutput $stdoutPath -RedirectStandardError $stderrPath
    $output = (Get-Content -LiteralPath $stdoutPath, $stderrPath -ErrorAction SilentlyContinue) -join [Environment]::NewLine

    Assert-True ($process.ExitCode -eq 0) "The installer launcher should work from a directory with spaces and install successfully. Output: $output"
    Assert-True (Test-Path -LiteralPath (Join-Path $destinationRoot "Autodesk\ApplicationPlugins\InventorAssemblyGen.bundle\Contents\InventorAssemblyGen.AddIn.dll")) "The launcher did not install the add-in bundle."

    Write-Output "PASS: installer launcher handles a source directory with spaces and a trailing batch path separator."
}
finally {
    $env:APPDATA = $previousAppData
    $env:PATH = $previousPath
    if (Test-Path -LiteralPath $testRoot) {
        Remove-Item -LiteralPath $testRoot -Recurse -Force
    }
}
