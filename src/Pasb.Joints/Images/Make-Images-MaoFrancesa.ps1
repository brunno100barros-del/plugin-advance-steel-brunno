# Gera as imagens das abas da ligação "PASB - Mão francesa" (PNG embutidos na PasbJoints.dll).
# Rodar quando mudar algum desenho:  powershell -NoProfile -File src\Pasb.Joints\Images\Make-Images-MaoFrancesa.ps1
Add-Type -AssemblyName System.Drawing
$dir = $PSScriptRoot
$W = 240; $H = 260
$ink = [System.Drawing.Color]::FromArgb(18, 21, 26)
$blue = [System.Drawing.Color]::FromArgb(30, 100, 160)
$steel = [System.Drawing.Color]::FromArgb(200, 205, 212)
$plateC = [System.Drawing.Color]::FromArgb(150, 175, 205)
$weldC = [System.Drawing.Color]::FromArgb(210, 40, 40)
$angC = [System.Drawing.Color]::FromArgb(230, 200, 80)
$boltC = [System.Drawing.Color]::FromArgb(60, 60, 60)

function New-Canvas([string]$title) {
    $bmp = New-Object System.Drawing.Bitmap $W, $H
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'ClearTypeGridFit'
    $g.Clear([System.Drawing.Color]::White)
    $f = New-Object System.Drawing.Font 'Segoe UI', 9, ([System.Drawing.FontStyle]::Bold)
    $g.DrawString($title, $f, (New-Object System.Drawing.SolidBrush $ink), 8, 6)
    return @($bmp, $g)
}
function Pen($c, [float]$w = 1.5) { New-Object System.Drawing.Pen $c, $w }
function Brush($c) { New-Object System.Drawing.SolidBrush $c }
function Label($g, [string]$t, [float]$x, [float]$y, $c = $blue, [float]$size = 8) {
    $f = New-Object System.Drawing.Font 'Consolas', $size, ([System.Drawing.FontStyle]::Bold)
    $g.DrawString($t, $f, (Brush $c), $x, $y)
}
function Note($g, [string]$t, [float]$y) {
    $f = New-Object System.Drawing.Font 'Consolas', 7.5
    $g.DrawString($t, $f, (Brush $blue), 8, $y)
}
function DimH($g, [float]$x1, [float]$x2, [float]$y, [string]$t) {
    $p = Pen $blue 1; $g.DrawLine($p, $x1, $y, $x2, $y); $g.DrawLine($p, $x1, $y - 4, $x1, $y + 4); $g.DrawLine($p, $x2, $y - 4, $x2, $y + 4)
    Label $g $t (($x1 + $x2) / 2 - 4) ($y - 14)
}
function DimV($g, [float]$x, [float]$y1, [float]$y2, [string]$t) {
    $p = Pen $blue 1; $g.DrawLine($p, $x, $y1, $x, $y2); $g.DrawLine($p, $x - 4, $y1, $x + 4, $y1); $g.DrawLine($p, $x - 4, $y2, $x + 4, $y2)
    Label $g $t ($x + 3) (($y1 + $y2) / 2 - 6)
}
function Bolt($g, [float]$x, [float]$y) { $g.FillEllipse((Brush $boltC), $x - 4, $y - 4, 8, 8) }
function Save($pair, [string]$name) { $pair[1].Dispose(); $pair[0].Save((Join-Path $dir $name), [System.Drawing.Imaging.ImageFormat]::Png); $pair[0].Dispose() }

# Vista ao longo da tesoura (olhando a lateral da terça): eixo da tesoura em x=40, banzo embaixo, terça em cima.
function Scene($g, [bool]$plate = $true) {
    $dash = Pen $steel 1; $dash.DashStyle = 'Dash'
    $g.DrawLine($dash, 40, 30, 40, 200); Label $g 'eixo' 22 200 $ink 7
    $g.FillRectangle((Brush $steel), 20, 160, 40, 16); $g.DrawRectangle((Pen $ink 1), 20, 160, 40, 16)       # banzo (seção)
    $g.FillRectangle((Brush $steel), 10, 40, 225, 30); $g.DrawRectangle((Pen $ink 1), 10, 40, 225, 30)        # terça (lateral)
    Label $g 'terça (lateral)' 60 46 $ink 7; Label $g 'banzo' 4 178 $ink 7
    if ($plate) {
        $pts = [System.Drawing.PointF[]]@((New-Object System.Drawing.PointF 60, 176), (New-Object System.Drawing.PointF 100, 176),
            (New-Object System.Drawing.PointF 100, 140), (New-Object System.Drawing.PointF 88, 128), (New-Object System.Drawing.PointF 60, 128))
        $g.FillPolygon((Brush $plateC), $pts); $g.DrawPolygon((Pen $ink 1), $pts)
        $g.DrawLine((Pen $weldC 3), 60, 160, 60, 176)
    }
    $g.DrawLine((Pen $angC 7), 76, 152, 182, 52)
    Bolt $g 84 145; Bolt $g 172 58
}

# 1 - Geral
$c = New-Canvas '1 - Geral'; $g = $c[1]; Scene $g
DimH $g 40 172 222 '2'; DimV $g 210 58 70 '3'
Note $g '1 lados: os dois, só + ou só -' 236
Save $c 'pasb_mf_geral.png'

# 2 - Mão francesa
$c = New-Canvas '2 - Mão francesa'; $g = $c[1]; Scene $g
Label $g '1 2' 130 96; DimV $g 196 52 58 '5'; DimV $g 56 145 154 '6'
Note $g '1 perfil (L ou outro)  2 material' 214
Note $g '3 quina ao furo  4 quina embaixo/cima' 228
Note $g 'a aba encosta na lateral (alma) da terça' 242
Save $c 'pasb_mf_barra.png'

# 3 - Chapa no banzo
$c = New-Canvas '3 - Chapa no banzo'; $g = $c[1]; Scene $g
DimH $g 60 100 112 '3'; DimV $g 112 128 160 '4'; DimV $g 112 160 176 '5'
DimH $g 60 84 198 '8'; DimV $g 92 145 160 '9'
Label $g '7' 92 118; Label $g '10' 44 140 $weldC
Note $g '1 espessura  2 material  6 folga da face' 214
Note $g '10 solda na face lateral do banzo' 228
Note $g 'chapa no plano da alma da terça' 242
Save $c 'pasb_mf_chapa.png'

# 4 - Parafusos na terça
$c = New-Canvas '4 - Parafusos na terça'; $g = $c[1]; Scene $g
Bolt $g 163 66; DimV $g 150 58 66 '2'
Note $g 'norma, classe, diâmetro e conjunto' 214
Note $g '1 nº  2 espaçamento  3 folga do furo' 228
Note $g 'atravessa a aba e a alma da terça' 242
Save $c 'pasb_mf_paraf_terca.png'

# 5 - Parafusos na chapa
$c = New-Canvas '5 - Parafusos na chapa'; $g = $c[1]; Scene $g
Bolt $g 93 137; DimV $g 104 137 145 '2'
Note $g 'norma, classe, diâmetro e conjunto' 214
Note $g '1 nº  2 espaçamento  3 folga do furo' 228
Note $g 'atravessa a aba e a chapa do banzo' 242
Save $c 'pasb_mf_paraf_chapa.png'
