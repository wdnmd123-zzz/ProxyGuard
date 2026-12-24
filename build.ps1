$ErrorActionPreference = "Stop"
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$icoPath = Join-Path $dir "ProxyGuard.ico"
$exePath = Join-Path $dir "ProxyGuard.exe"
$srcPath = Join-Path $dir "ProxyGuard.cs"
$agpSrcPath = Join-Path $dir "AntigravityProxy.cs"
$agpPanelSrcPath = Join-Path $dir "AntigravityPanel.cs"
$appProxySrcPath = Join-Path $dir "AppProxy.cs"
$appProxyPanelSrcPath = Join-Path $dir "AppProxyPanel.cs"
$manifestPath = Join-Path $dir "app.manifest"
$payloadDllPath = Join-Path $dir "payload\version.dll"

# 0. Payload sanity check (embedded version.dll must exist)
if (-not (Test-Path -LiteralPath $payloadDllPath)) {
    throw "Missing payload DLL: $payloadDllPath (copy it from the antigravity-proxy-monitor plugin payload directory)"
}

# 1. Generate a crisp 48x48 multi-color shield icon (.ico) for the EXE and Desktop shortcut
Add-Type -AssemblyName System.Drawing
$bmp = New-Object System.Drawing.Bitmap 48, 48
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.Clear([System.Drawing.Color]::Transparent)

$shield = [System.Drawing.PointF[]]@(
    (New-Object System.Drawing.PointF 24, 3),
    (New-Object System.Drawing.PointF 42, 9.5),
    (New-Object System.Drawing.PointF 39.5, 28),
    (New-Object System.Drawing.PointF 24, 45),
    (New-Object System.Drawing.PointF 8.5, 28),
    (New-Object System.Drawing.PointF 6, 9.5)
)
$brush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(22, 163, 74))
$pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(15, 118, 52)), 3.0
$g.FillPolygon($brush, $shield)
$g.DrawPolygon($pen, $shield)

# White letter "P"
$pPen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), 4.5
$pPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
$pPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
$g.DrawLine($pPen, 19.5, 14.5, 19.5, 34.0)
$g.DrawArc($pPen, 17.5, 14.5, 18.0, 15.0, -90.0, 180.0)

$msPng = New-Object System.IO.MemoryStream
$bmp.Save($msPng, [System.Drawing.Imaging.ImageFormat]::Png)
$pngBytes = $msPng.ToArray()

# Write standard PNG-in-ICO container (supported natively since Windows Vista)
$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([uint16]0)       # Reserved
$bw.Write([uint16]1)       # Type = ICO
$bw.Write([uint16]1)       # Image count = 1
$bw.Write([byte]48)        # Width
$bw.Write([byte]48)        # Height
$bw.Write([byte]0)         # Color palette
$bw.Write([byte]0)         # Reserved
$bw.Write([uint16]1)       # Color planes
$bw.Write([uint16]32)      # Bits per pixel
$bw.Write([uint32]$pngBytes.Length)
$bw.Write([uint32]22)      # Offset to PNG data
$bw.Write($pngBytes)
$bw.Dispose()
$fs.Dispose()
$msPng.Dispose()
$pPen.Dispose()
$pen.Dispose()
$brush.Dispose()
$g.Dispose()
$bmp.Dispose()

# 2. Compress payload\version.dll with Deflate into a temporary file (cuts EXE size by ~660 KB)
#    and compile ProxyGuard.exe (x64, native winexe, zero external dependencies).
#    The compressed DLL is embedded as "ProxyGuard.payload.version.dll.deflate".
$compressedPayloadPath = Join-Path $env:TEMP ("ProxyGuard_version_" + $PID + ".dll.deflate")
try {
    $rawPayload = [System.IO.File]::ReadAllBytes($payloadDllPath)
    $outFs = [System.IO.File]::Create($compressedPayloadPath)
    try {
        $ds = New-Object System.IO.Compression.DeflateStream($outFs, [System.IO.Compression.CompressionLevel]::Optimal, $true)
        try {
            $ds.Write($rawPayload, 0, $rawPayload.Length)
        } finally {
            $ds.Dispose()
        }
    } finally {
        $outFs.Dispose()
    }
    $compressedLen = (Get-Item -LiteralPath $compressedPayloadPath).Length
    Write-Host ("Compressed payload: {0} -> {1} bytes ({2:P1} saved)" -f $rawPayload.Length, $compressedLen, (1 - ($compressedLen / $rawPayload.Length)))

    & $csc `
        /nologo `
        /target:winexe `
        /platform:x64 `
        /optimize+ `
        /codepage:65001 `
        /utf8output `
        "/win32icon:$icoPath" `
        "/win32manifest:$manifestPath" `
        "/resource:$compressedPayloadPath,ProxyGuard.payload.version.dll.deflate" `
        "/out:$exePath" `
        /r:System.dll `
        /r:System.Core.dll `
        /r:System.Drawing.dll `
        /r:System.Windows.Forms.dll `
        "$srcPath" `
        "$agpSrcPath" `
        "$agpPanelSrcPath" `
        "$appProxySrcPath" `
        "$appProxyPanelSrcPath"

    if ($LASTEXITCODE -ne 0) {
        throw "csc.exe failed with exit code $LASTEXITCODE"
    }
} finally {
    if (Test-Path -LiteralPath $compressedPayloadPath) {
        Remove-Item -LiteralPath $compressedPayloadPath -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "Built successfully: $exePath ($((Get-Item $exePath).Length) bytes)"
