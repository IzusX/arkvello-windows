# Original folder and zipper mark. Rasterize each ICO frame from the same vector paths.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore,WindowsBase
$sizes = 16,20,24,32,40,48,64,128,256
$images = foreach ($size in $sizes) {
    $drawing = [Windows.Media.DrawingVisual]::new()
    $dc = $drawing.RenderOpen()
    $dc.PushTransform([Windows.Media.ScaleTransform]::new($size/64,$size/64))
    function Draw-Shape([string]$path, [string]$fill) {
        $brush = [Windows.Media.SolidColorBrush]::new([Windows.Media.ColorConverter]::ConvertFromString($fill))
        $dc.DrawGeometry($brush, $null, [Windows.Media.Geometry]::Parse($path))
    }
    Draw-Shape 'M4,16 Q4,10 10,10 L23,10 Q26,10 29,14 L32,17 H54 Q60,17 60,23 V49 Q60,55 54,55 H10 Q4,55 4,49 Z' '#17439E'
    Draw-Shape 'M8,22 H56 V35 H8 Z' '#B5EFFF'
    $gradient = [Windows.Media.LinearGradientBrush]::new([Windows.Media.Colors]::DeepSkyBlue,[Windows.Media.Colors]::RoyalBlue,65)
    $dc.DrawGeometry($gradient,$null,[Windows.Media.Geometry]::Parse('M2,30 Q2,26 7,26 H57 Q62,26 62,30 L60,50 Q60,56 53,56 H11 Q4,56 4,50 Z'))
    Draw-Shape 'M34,26 H46 V56 H34 Z' '#163576'
    Draw-Shape 'M36,26 H41 V29 H44 V32 H39 V35 H36 V32 H39 V29 H36 Z M39,35 H44 V38 H39 Z' '#B6ECFF'
    Draw-Shape 'M36,40 Q36,39 38,39 H42 Q44,39 44,40 L46,50 Q46,52 44,52 H36 Q34,52 34,50 Z M38,46 V49 H42 V46 Z' '#FFFFFF'
    $dc.Pop()
    $dc.Close()
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($size,$size,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($drawing)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [IO.MemoryStream]::new()
    $encoder.Save($stream)
    ,$stream.ToArray()
    $stream.Dispose()
}
$writer = [IO.BinaryWriter]::new([IO.File]::Create("$PSScriptRoot\..\src\Arkvello.WinUI\Assets\Arkvello.ico"))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$images.Count)
    $offset = 6 + $images.Count * 16
    for ($i=0; $i -lt $images.Count; ++$i) {
        $writer.Write([byte]($sizes[$i] % 256))
        $writer.Write([byte]($sizes[$i] % 256))
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([int]$images[$i].Length)
        $writer.Write([int]$offset)
        $offset += $images[$i].Length
    }
    foreach ($bytes in $images) { $writer.Write([byte[]]$bytes) }
} finally { $writer.Dispose() }
