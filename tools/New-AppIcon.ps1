Add-Type -AssemblyName System.Drawing

function New-RoundedRectanglePath {
    param(
        [float]$X,
        [float]$Y,
        [float]$Width,
        [float]$Height,
        [float]$Radius
    )

    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $diameter = $Radius * 2
    $path.AddArc($X, $Y, $diameter, $diameter, 180, 90)
    $path.AddArc($X + $Width - $diameter, $Y, $diameter, $diameter, 270, 90)
    $path.AddArc($X + $Width - $diameter, $Y + $Height - $diameter, $diameter, $diameter, 0, 90)
    $path.AddArc($X, $Y + $Height - $diameter, $diameter, $diameter, 90, 90)
    $path.CloseFigure()
    return $path
}

function New-IconPng {
    param([int]$Size)

    $bitmap = [System.Drawing.Bitmap]::new($Size, $Size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.Clear([System.Drawing.Color]::Transparent)
    $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $graphics.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $graphics.ScaleTransform($Size / 256.0, $Size / 256.0)

    $tile = New-RoundedRectanglePath 12 12 232 232 48
    $background = [System.Drawing.Drawing2D.LinearGradientBrush]::new(
        [System.Drawing.Rectangle]::new(12, 12, 232, 232),
        [System.Drawing.Color]::FromArgb(255, 10, 24, 46),
        [System.Drawing.Color]::FromArgb(255, 16, 52, 76),
        [System.Drawing.Drawing2D.LinearGradientMode]::ForwardDiagonal)
    $border = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(255, 40, 94, 118), 2)
    $graphics.FillPath($background, $tile)
    $graphics.DrawPath($border, $tile)

    $wheelPen = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(255, 66, 226, 207), 9)
    $wheelPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $wheelPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $innerWheelPen = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(255, 143, 249, 235), 3)
    $graphics.DrawEllipse($wheelPen, 38, 126, 68, 68)
    $graphics.DrawEllipse($wheelPen, 150, 126, 68, 68)
    $graphics.DrawEllipse($innerWheelPen, 46, 134, 52, 52)
    $graphics.DrawEllipse($innerWheelPen, 158, 134, 52, 52)

    $rear = [System.Drawing.PointF]::new(72, 160)
    $front = [System.Drawing.PointF]::new(184, 160)
    $crank = [System.Drawing.PointF]::new(128, 160)
    $seat = [System.Drawing.PointF]::new(104, 98)
    $head = [System.Drawing.PointF]::new(154, 102)
    $frame = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(255, 236, 248, 255), 10)
    $frame.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $frame.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $frame.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $accent = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(255, 66, 226, 207), 6)
    $accent.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $accent.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $accent.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $graphics.DrawLine($frame, $rear, $seat)
    $graphics.DrawLine($frame, $seat, $crank)
    $graphics.DrawLine($accent, $rear, $crank)
    $graphics.DrawLine($frame, $crank, $head)
    $graphics.DrawLine($frame, $head, $front)
    $graphics.DrawLine($accent, $seat, [System.Drawing.PointF]::new(96, 82))
    $graphics.DrawLine($accent, [System.Drawing.PointF]::new(82, 82), [System.Drawing.PointF]::new(111, 82))
    $graphics.DrawLine($accent, $head, [System.Drawing.PointF]::new(163, 82))
    $graphics.DrawLine($accent, [System.Drawing.PointF]::new(153, 82), [System.Drawing.PointF]::new(178, 82))

    $hub = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 255, 195, 84))
    $hubOutline = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(255, 10, 24, 46), 3)
    $graphics.FillEllipse($hub, 119, 151, 18, 18)
    $graphics.DrawEllipse($hubOutline, 119, 151, 18, 18)

    $bluetooth = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(255, 119, 217, 255), 6)
    $bluetooth.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $bluetooth.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $bluetooth.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $graphics.DrawLine($bluetooth, 128, 28, 128, 67)
    $graphics.DrawLine($bluetooth, 128, 28, 149, 45)
    $graphics.DrawLine($bluetooth, 149, 45, 128, 62)
    $graphics.DrawLine($bluetooth, 128, 62, 149, 79)
    $graphics.DrawLine($bluetooth, 149, 79, 128, 96)
    $graphics.DrawLine($bluetooth, 106, 45, 149, 79)
    $graphics.DrawLine($bluetooth, 106, 79, 149, 45)

    $stream = [System.IO.MemoryStream]::new()
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngBytes = $stream.ToArray()

    $stream.Dispose()
    $graphics.Dispose()
    $bitmap.Dispose()
    $tile.Dispose()
    $background.Dispose()
    $border.Dispose()
    $wheelPen.Dispose()
    $innerWheelPen.Dispose()
    $frame.Dispose()
    $accent.Dispose()
    $hub.Dispose()
    $hubOutline.Dispose()
    $bluetooth.Dispose()

    return ,$pngBytes
}

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$images = foreach ($size in $sizes) {
    New-IconPng -Size $size
}

$iconPath = Join-Path $PSScriptRoot '..\src\RacerSBridge.ico'
$iconPath = [System.IO.Path]::GetFullPath($iconPath)
$fileStream = [System.IO.File]::Create($iconPath)
$writer = [System.IO.BinaryWriter]::new($fileStream)
$writer.Write([UInt16]0)
$writer.Write([UInt16]1)
$writer.Write([UInt16]$sizes.Count)

$offset = 6 + (16 * $sizes.Count)
for ($index = 0; $index -lt $sizes.Count; $index++) {
    $size = $sizes[$index]
    $image = $images[$index]
    $dimension = if ($size -eq 256) { [byte]0 } else { [byte]$size }
    $writer.Write($dimension)
    $writer.Write($dimension)
    $writer.Write([byte]0)
    $writer.Write([byte]0)
    $writer.Write([UInt16]1)
    $writer.Write([UInt16]32)
    $writer.Write([UInt32]$image.Length)
    $writer.Write([UInt32]$offset)
    $offset += $image.Length
}

foreach ($image in $images) {
    $writer.Write($image)
}

$writer.Dispose()
$fileStream.Dispose()
Write-Output $iconPath
