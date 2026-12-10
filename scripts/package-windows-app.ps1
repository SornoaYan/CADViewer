param(
    [Parameter(Mandatory = $true)]
    [string]$OcctBinDir,
    [string]$Version = "v0.3.0",
    [string]$ZipPath = "",
    [switch]$StageNativeOnly
)

$ErrorActionPreference = "Stop"

$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$NativeDir = Join-Path $RepoRoot "src\CADViewer.Kernel\runtimes\win-x64\native"
$CadKernelDll = Join-Path $NativeDir "cadkernel.dll"

if (-not (Test-Path $CadKernelDll)) {
    throw "Missing native kernel DLL: $CadKernelDll"
}
if (-not (Test-Path $OcctBinDir)) {
    throw "Missing OCCT bin directory: $OcctBinDir"
}

function Find-Dumpbin {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswhere) {
        $vsPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
        if ($vsPath) {
            $found = Get-ChildItem -Path (Join-Path $vsPath "VC\Tools\MSVC") -Recurse -Filter "dumpbin.exe" -ErrorAction SilentlyContinue |
                Where-Object { $_.FullName -match "Hostx64\\x64\\dumpbin\.exe$" } |
                Select-Object -First 1
            if ($found) { return $found.FullName }
        }
    }
    return $null
}

Write-Host "==> Staging transitive OCCT runtime DLLs from $OcctBinDir..."
$dumpbin = Find-Dumpbin
if ($dumpbin) {
    Write-Host "    Using dumpbin: $dumpbin"
    $queue = New-Object System.Collections.Generic.Queue[string]
    $visited = New-Object System.Collections.Generic.HashSet[string]([System.StringComparer]::OrdinalIgnoreCase)
    $queue.Enqueue($CadKernelDll)
    [void]$visited.Add("cadkernel.dll")

    $copied = 0
    while ($queue.Count -gt 0) {
        $current = $queue.Dequeue()
        $out = & $dumpbin /nologo /dependents $current
        foreach ($line in $out) {
            if ($line -match '^\s+([A-Za-z0-9._-]+\.dll)\s*$') {
                $depName = $Matches[1]
                if ($visited.Contains($depName)) { continue }
                [void]$visited.Add($depName)

                $srcDll = Join-Path $OcctBinDir $depName
                if (Test-Path $srcDll) {
                    $dstDll = Join-Path $NativeDir $depName
                    Copy-Item -Path $srcDll -Destination $dstDll -Force
                    $queue.Enqueue($dstDll)
                    $copied++
                }
            }
        }
    }
    Write-Host "    Staged $copied transitive runtime DLLs into $NativeDir"
} else {
    Write-Host "    dumpbin not found; copying all DLLs from $OcctBinDir"
    Copy-Item -Path (Join-Path $OcctBinDir "*.dll") -Destination $NativeDir -Force
}

if ($StageNativeOnly) {
    exit 0
}

$PublishDir = Join-Path $RepoRoot "out\win-x64\CADViewer"
if (Test-Path $PublishDir) {
    Remove-Item -Path $PublishDir -Recurse -Force
}

Write-Host "==> Publishing self-contained Windows x64 release ($Version)..."
$env:AVALONIA_TELEMETRY_OPTOUT = "1"
dotnet publish (Join-Path $RepoRoot "src\CADViewer.App\CADViewer.App.csproj") `
    -c Release -r win-x64 --self-contained true `
    -o $PublishDir

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

# Copy bundled sample STEP
$SampleSrc = Join-Path $RepoRoot "samples\demo_block_with_hole.step"
if (Test-Path $SampleSrc) {
    $SampleDstDir = Join-Path $PublishDir "samples"
    New-Item -ItemType Directory -Path $SampleDstDir -Force | Out-Null
    Copy-Item -Path $SampleSrc -Destination $SampleDstDir -Force
}

# Also place native DLLs alongside CADViewer.App.exe for reliable Windows DLL resolution
Copy-Item -Path (Join-Path $NativeDir "*.dll") -Destination $PublishDir -Force

# Remove debug symbols to keep portable release compact
Get-ChildItem -Path $PublishDir -Recurse -Filter "*.pdb" | Remove-Item -Force

if ($ZipPath) {
    $FullZipPath = if ([System.IO.Path]::IsPathRooted($ZipPath)) { $ZipPath } else { Join-Path $RepoRoot $ZipPath }
    $ZipDir = Split-Path -Parent $FullZipPath
    if (-not (Test-Path $ZipDir)) {
        New-Item -ItemType Directory -Path $ZipDir -Force | Out-Null
    }
    if (Test-Path $FullZipPath) {
        Remove-Item -Path $FullZipPath -Force
    }
    Write-Host "==> Creating Windows release archive: $FullZipPath"
    Compress-Archive -Path (Join-Path $PublishDir "*") -DestinationPath $FullZipPath -Force
    Get-Item $FullZipPath | Select-Object Name, Length
}
