# Draws the kid logo and writes logo.png and app.ico next to this script. Run it only to change the artwork.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function Brush($hex) { New-Object System.Drawing.SolidBrush ([System.Drawing.ColorTranslator]::FromHtml($hex)) }
function Line($hex, $width) {
    $pen = New-Object System.Drawing.Pen ([System.Drawing.ColorTranslator]::FromHtml($hex)), $width
    $pen.StartCap = $pen.EndCap = 'Round'
    $pen
}

# All coordinates are on a 256 x 256 canvas and scaled to the size asked for.
function New-Logo($size) {
    $bitmap = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode = 'AntiAlias'
    $g.ScaleTransform($size / 256, $size / 256)

    $g.FillEllipse((Brush '#4F8DF7'), 0, 0, 256, 256)
    $g.FillEllipse((Brush '#F6C39B'), 30, 118, 38, 44)     # ears
    $g.FillEllipse((Brush '#F6C39B'), 188, 118, 38, 44)
    $g.FillEllipse((Brush '#FFD3AE'), 48, 52, 160, 166)    # face

    $hair = Brush '#6B3F23'
    $g.FillPie($hair, 46, 44, 164, 130, 180, 180)          # top of the head
    $g.FillEllipse((Brush '#FFD3AE'), 66, 90, 76, 44)      # fringe cut-outs
    $g.FillEllipse((Brush '#FFD3AE'), 128, 94, 62, 36)
    $g.DrawBezier((Line '#6B3F23' 15), 124, 52, 118, 20, 146, 12, 160, 28)   # tuft

    foreach ($x in 80, 148) {
        $g.FillEllipse((Brush '#2B2B33'), $x, 126, 28, 34)  # eyes
        $g.FillEllipse((Brush '#FFFFFF'), ($x + 14), 131, 10, 10)
    }
    $g.FillEllipse((Brush '#FF9C8F'), 62, 162, 30, 17)     # cheeks
    $g.FillEllipse((Brush '#FF9C8F'), 164, 162, 30, 17)
    $g.FillPie((Brush '#8E3B3B'), 100, 152, 56, 46, 0, 180)  # open smile
    $g.FillPie((Brush '#FFFFFF'), 108, 166, 40, 18, 0, 180)
    $g.Dispose()
    $bitmap
}

function Get-Png($size) {
    $stream = New-Object System.IO.MemoryStream
    $bitmap = New-Logo $size
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    , $stream.ToArray()
}

[System.IO.File]::WriteAllBytes("$PSScriptRoot\logo.png", (Get-Png 256))

# An .ico file is a small index followed by one PNG per size.
$sizes = 16, 24, 32, 48, 64, 128, 256
$images = foreach ($size in $sizes) { , (Get-Png $size) }
$writer = New-Object System.IO.BinaryWriter ([System.IO.File]::Create("$PSScriptRoot\app.ico"))
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $edge = [byte]($sizes[$i] % 256)                        # 0 means 256
    $writer.Write($edge); $writer.Write($edge); $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([uint16]1); $writer.Write([uint16]32)
    $writer.Write([uint32]$images[$i].Length); $writer.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($image in $images) { $writer.Write([byte[]]$image) }
$writer.Close()
Write-Output "Wrote logo.png and app.ico"
