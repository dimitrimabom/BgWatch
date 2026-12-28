# Génère les images de l'installateur (bandeau et petite icône) en plusieurs tailles. Windows seulement.
Add-Type -AssemblyName System.Drawing
$out = Join-Path $PSScriptRoot 'images'
New-Item -ItemType Directory -Force $out | Out-Null
function C($h) { [System.Drawing.ColorTranslator]::FromHtml($h) }
function Ring($g, $cx, $cy, $r, $w) {
    $pt = New-Object System.Drawing.Pen (C '#2a3442'), $w
    $g.DrawEllipse($pt, $cx - $r, $cy - $r, 2 * $r, 2 * $r)
    $pa = New-Object System.Drawing.Pen (C '#7aa7ff'), $w
    $pa.StartCap = 'Round'; $pa.EndCap = 'Round'
    $g.DrawArc($pa, $cx - $r, $cy - $r, 2 * $r, 2 * $r, -90, 250)
    $d = $w * 0.9
    $g.FillEllipse((New-Object System.Drawing.SolidBrush (C '#7aa7ff')), $cx - $d, $cy - $d, 2 * $d, 2 * $d)
}
function New-Canvas($w, $h) {
    $b = New-Object System.Drawing.Bitmap $w, $h, ([System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $g = [System.Drawing.Graphics]::FromImage($b)
    $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'
    $g.Clear((C '#0c1015'))
    return @($b, $g)
}
foreach ($pct in 100, 125, 150, 200) {
    $k = $pct / 100.0
    # Bandeau 164 x 314
    $b, $g = New-Canvas ([int](164 * $k)) ([int](314 * $k))
    Ring $g (82 * $k) (110 * $k) (34 * $k) (9 * $k)
    $sf = New-Object System.Drawing.StringFormat; $sf.Alignment = 'Center'
    $g.DrawString('BgWatch', (New-Object System.Drawing.Font 'Segoe UI', (16.5 * $k), 'Bold', 'Point'), (New-Object System.Drawing.SolidBrush (C '#edf1f7')), (New-Object System.Drawing.PointF (82 * $k), (172 * $k)), $sf)
    $f2 = New-Object System.Drawing.Font 'Segoe UI', (8.25 * $k), 'Regular', 'Point'
    $br = New-Object System.Drawing.SolidBrush (C '#a3afbf')
    $g.DrawString("Ce qui tourne sur", $f2, $br, (New-Object System.Drawing.PointF (82 * $k), (205 * $k)), $sf)
    $g.DrawString("votre PC, d'un coup d'oeil", $f2, $br, (New-Object System.Drawing.PointF (82 * $k), (220 * $k)), $sf)
    $b.Save((Join-Path $out "wizard-$pct.bmp"), [System.Drawing.Imaging.ImageFormat]::Bmp); $g.Dispose(); $b.Dispose()
    # Petite icône 55 x 55
    $b, $g = New-Canvas ([int][math]::Round(55 * $k)) ([int][math]::Round(55 * $k))
    Ring $g (27.5 * $k) (27.5 * $k) (14 * $k) (5 * $k)
    $b.Save((Join-Path $out "small-$pct.bmp"), [System.Drawing.Imaging.ImageFormat]::Bmp); $g.Dispose(); $b.Dispose()
}
