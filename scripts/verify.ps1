$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
$log = Join-Path $root 'verify-output.txt'
Set-Location $root

# NuGetAudit=false skips the online vulnerability lookup, which is what the sandbox blocks.
$core = 'InventorAssemblyGen.Core\InventorAssemblyGen.Core.csproj'
$tests = 'InventorAssemblyGen.Core.Tests\InventorAssemblyGen.Core.Tests.csproj'

& {
    "=== BUILD CORE ==="
    dotnet build $core --nologo -v minimal -p:NuGetAudit=false
    "build exit code: $LASTEXITCODE"
    "=== RUN TESTS ==="
    dotnet run --project $tests --nologo -p:NuGetAudit=false
    "tests exit code: $LASTEXITCODE"
} 2>&1 | Tee-Object -FilePath $log

Write-Host "`nOutput saved to $log - paste its contents back to the assistant."
