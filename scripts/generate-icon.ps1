[CmdletBinding()]
param(
    [string]$Output = (Join-Path $PSScriptRoot '..\src\FlashCheck.App\Assets\FlashCheck.ico'),
    [string]$Preview = (Join-Path $PSScriptRoot '..\src\FlashCheck.App\Assets\FlashCheck.png')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase

function New-IconFrame([int]$Size) {
    $scale = $Size / 512.0
    $visual = [System.Windows.Media.DrawingVisual]::new()
    $context = $visual.RenderOpen()
    try {
        $context.PushTransform([System.Windows.Media.ScaleTransform]::new($scale, $scale))

        $gradient = [System.Windows.Media.LinearGradientBrush]::new()
        $gradient.StartPoint = [System.Windows.Point]::new(0.14, 0.09)
        $gradient.EndPoint = [System.Windows.Point]::new(0.86, 0.91)
        $gradient.GradientStops.Add([System.Windows.Media.GradientStop]::new([System.Windows.Media.Color]::FromRgb(0x82, 0xAC, 0xFF), 0.0))
        $gradient.GradientStops.Add([System.Windows.Media.GradientStop]::new([System.Windows.Media.Color]::FromRgb(0x5F, 0x83, 0xF5), 0.52))
        $gradient.GradientStops.Add([System.Windows.Media.GradientStop]::new([System.Windows.Media.Color]::FromRgb(0x40, 0x58, 0xD7), 1.0))
        $context.DrawRoundedRectangle($gradient, $null, [System.Windows.Rect]::new(24, 24, 464, 464), 118, 118)

        $white = [System.Windows.Media.Brushes]::White
        $outline = [System.Windows.Media.Pen]::new($white, 30)
        $outline.LineJoin = [System.Windows.Media.PenLineJoin]::Round
        $context.DrawRoundedRectangle($null, $outline, [System.Windows.Rect]::new(92, 118, 328, 276), 56, 56)

        $dividerBrush = [System.Windows.Media.SolidColorBrush]::new([System.Windows.Media.Color]::FromArgb(140, 255, 255, 255))
        $divider = [System.Windows.Media.Pen]::new($dividerBrush, 18)
        $divider.StartLineCap = [System.Windows.Media.PenLineCap]::Round
        $divider.EndLineCap = [System.Windows.Media.PenLineCap]::Round
        $context.DrawLine($divider, [System.Windows.Point]::new(108, 310), [System.Windows.Point]::new(404, 310))
        $context.DrawEllipse($white, $null, [System.Windows.Point]::new(140, 350), 14, 14)

        $check = [System.Windows.Media.Pen]::new($white, 40)
        $check.StartLineCap = [System.Windows.Media.PenLineCap]::Round
        $check.EndLineCap = [System.Windows.Media.PenLineCap]::Round
        $check.LineJoin = [System.Windows.Media.PenLineJoin]::Round
        $geometry = [System.Windows.Media.StreamGeometry]::new()
        $stream = $geometry.Open()
        $stream.BeginFigure([System.Windows.Point]::new(164, 247), $false, $false)
        $stream.PolyLineTo([System.Windows.Point[]]@(
            [System.Windows.Point]::new(229, 305),
            [System.Windows.Point]::new(353, 177)
        ), $true, $false)
        $stream.Close()
        $geometry.Freeze()
        $context.DrawGeometry($null, $check, $geometry)
        $context.Pop()
    }
    finally {
        $context.Close()
    }

    $bitmap = [System.Windows.Media.Imaging.RenderTargetBitmap]::new(
        $Size, $Size, 96, 96, [System.Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = [System.Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $memory = [System.IO.MemoryStream]::new()
    $encoder.Save($memory)
    return $memory.ToArray()
}

$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
$frames = foreach ($size in $sizes) {
    [pscustomobject]@{ Size = $size; Bytes = (New-IconFrame $size) }
}

$resolvedOutput = [System.IO.Path]::GetFullPath($Output)
[System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($resolvedOutput)) | Out-Null
$file = [System.IO.File]::Create($resolvedOutput)
$writer = [System.IO.BinaryWriter]::new($file)
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$frames.Count)
    $offset = 6 + (16 * $frames.Count)
    foreach ($frame in $frames) {
        $writer.Write([byte]($(if ($frame.Size -eq 256) { 0 } else { $frame.Size })))
        $writer.Write([byte]($(if ($frame.Size -eq 256) { 0 } else { $frame.Size })))
        $writer.Write([byte]0)
        $writer.Write([byte]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$frame.Bytes.Length)
        $writer.Write([uint32]$offset)
        $offset += $frame.Bytes.Length
    }
    foreach ($frame in $frames) {
        $writer.Write([byte[]]$frame.Bytes)
    }
}
finally {
    $writer.Dispose()
    $file.Dispose()
}

[System.IO.File]::WriteAllBytes([System.IO.Path]::GetFullPath($Preview), [byte[]]($frames | Where-Object Size -eq 256).Bytes)
Write-Host "Generated application icon: $resolvedOutput"
