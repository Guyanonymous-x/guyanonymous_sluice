<#
.SYNOPSIS
  Draws the Sluice icon (a gate holding water back) and writes it as a multi-size .ico file.
#>
param(
    [Parameter(Mandatory)][string]$IconFile,
    [string]$Preview
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-SluiceBitmap([int]$size) {
    $bitmap = New-Object Drawing.Bitmap $size, $size
    $art = [Drawing.Graphics]::FromImage($bitmap)
    $art.SmoothingMode = 'AntiAlias'
    $art.ScaleTransform($size / 32.0, $size / 32.0)
    $back = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(22, 78, 99))
    $water = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(56, 189, 248))
    $gate = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(241, 245, 249))
    $art.FillEllipse($back, 0, 0, 31.5, 31.5)
    $art.FillRectangle($water, 5, 9, 9, 17)     # held back, standing high
    $art.FillRectangle($water, 18, 21, 9, 5)    # the trickle let through
    $art.FillRectangle($gate, 14, 4, 4, 17)
    $art.FillRectangle($gate, 9, 4, 14, 3)
    $art.Dispose()
    return $bitmap
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$images = foreach ($size in $sizes) {
    $bitmap = New-SluiceBitmap $size
    $memory = New-Object IO.MemoryStream
    $bitmap.Save($memory, [Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    , $memory.ToArray()
}

$stream = [IO.File]::Create($IconFile)
$writer = New-Object IO.BinaryWriter $stream
$writer.Write([uint16]0)
$writer.Write([uint16]1)
$writer.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($index = 0; $index -lt $sizes.Count; $index++) {
    $side = [byte]($sizes[$index] % 256)
    $writer.Write($side)
    $writer.Write($side)
    $writer.Write([byte]0)
    $writer.Write([byte]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]32)
    $writer.Write([uint32]$images[$index].Length)
    $writer.Write([uint32]$offset)
    $offset += $images[$index].Length
}
foreach ($image in $images) { $writer.Write([byte[]]$image) }
$writer.Close()

if ($Preview) {
    # Large on the left; on the right the taskbar sizes, on a dark and a light taskbar.
    $sheet = New-Object Drawing.Bitmap 640, 300
    $art = [Drawing.Graphics]::FromImage($sheet)
    $art.TextRenderingHint = 'AntiAliasGridFit'
    $art.Clear([Drawing.Color]::White)
    $large = New-SluiceBitmap 256
    $art.DrawImageUnscaled($large, 22, 22)
    $font = New-Object Drawing.Font 'Segoe UI', 10
    $row = 40
    foreach ($bar in @(@{ Back = [Drawing.Color]::FromArgb(32, 32, 32); Ink = [Drawing.Brushes]::White; Name = 'Dark taskbar' },
                       @{ Back = [Drawing.Color]::FromArgb(238, 238, 238); Ink = [Drawing.Brushes]::Black; Name = 'Light taskbar' })) {
        $art.FillRectangle((New-Object Drawing.SolidBrush $bar.Back), 310, $row, 308, 84)
        $art.DrawString($bar.Name, $font, $bar.Ink, 320, $row + 6)
        $column = 326
        foreach ($size in 16, 24, 32, 48) {
            $small = New-SluiceBitmap $size
            $art.DrawImageUnscaled($small, $column, $row + 52 - [int]($size / 2))
            $small.Dispose()
            $column += $size + 34
        }
        $row += 128
    }
    $art.Dispose()
    $sheet.Save($Preview, [Drawing.Imaging.ImageFormat]::Png)
    $sheet.Dispose()
    $large.Dispose()
}
