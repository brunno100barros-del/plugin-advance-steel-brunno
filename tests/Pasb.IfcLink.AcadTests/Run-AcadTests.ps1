<#
.SYNOPSIS
  Testa o IFC vinculado no motor do AutoCAD 2027 (accoreconsole). Não abre nem altera o Advance Steel em uso.
.PARAMETER IfcReal
  Mede tempos e tamanhos com este IFC real (só leitura), em vez dos testes.
.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File tests\Pasb.IfcLink.AcadTests\Run-AcadTests.ps1
#>
param([string]$AcadDir = 'C:\Program Files\Autodesk\AutoCAD 2027', [string]$IfcReal = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
& dotnet build (Join-Path $root 'src\Pasb.IfcImport') -c Release -nologo -v q | Out-Null
& dotnet build $PSScriptRoot -c Release -nologo -v q | Select-String 'error' | Out-Host
$dll = Join-Path $PSScriptRoot 'bin\Release\net10.0-windows\Pasb.IfcLink.AcadTests.dll'
if (-not (Test-Path $dll)) { throw 'Teste não compilado.' }

$dir = Join-Path $env:TEMP ('pasb-link-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force "$dir\arq", "$dir\inst" | Out-Null
$utf8 = New-Object System.Text.UTF8Encoding($false)
$ifc = [IO.File]::ReadAllText((Join-Path $root 'tests\Pasb.IfcImport.Tests\fixtures\niveis.ifc'))
foreach ($f in 'arq\niveis.ifc', 'inst\niveis.ifc') { [IO.File]::WriteAllText("$dir\$f", $ifc, $utf8) }
# Revisão 2: cobertura 1 m mais alta. UTM: local a 493 km / 7.400 km, girado 30 graus.
$v2 = $ifc.Replace('IFCCARTESIANPOINT((0.0,0.0,6000.0))', 'IFCCARTESIANPOINT((0.0,0.0,7000.0))')
if ($v2 -eq $ifc) { throw 'Fixture sem a cota 6000.' }
[IO.File]::WriteAllText("$dir\niveis_v2.ifc", $v2, $utf8)
$extra = "#90001=IFCCARTESIANPOINT((493000000.0,7400000000.0,800000.0));`n#90002=IFCDIRECTION((0.8660254037844387,0.5,0.));`n#90003=IFCAXIS2PLACEMENT3D(#90001,#2,#90002);`n"
$i = $ifc.LastIndexOf('ENDSEC;')
[IO.File]::WriteAllText("$dir\utm.ifc", ($ifc.Substring(0, $i) + $extra + $ifc.Substring($i)).Replace('#10=IFCLOCALPLACEMENT($,#4);', '#10=IFCLOCALPLACEMENT($,#90003);'), $utf8)

$tpl = Get-ChildItem "$env:LOCALAPPDATA\Autodesk", "$AcadDir\UserDataCache" -Recurse -Filter 'acadiso.dwt' -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $tpl) { throw 'acadiso.dwt não encontrado.' }
Copy-Item $tpl.FullName "$dir\host.dwg"
$cmd = if ($IfcReal) { 'PASB_TESTE_GRANDE' } else { 'PASB_TESTE_VINCULO' }
[IO.File]::WriteAllText("$dir\t.scr", "SECURELOAD`n0`nNETLOAD`n`"$dll`"`n$cmd`nSECURELOAD`n1`nQUIT`nY`n", $utf8)
$env:PASB_TEST_DIR = $dir; $env:PASB_TEST_BIG = $IfcReal
$env:PASB_TEST_EXE = Join-Path $root 'src\Pasb.IfcImport\bin\Release\net10.0-windows\win-x64\Pasb.IfcImport.exe'
$p = Start-Process "$AcadDir\accoreconsole.exe" -ArgumentList "/i `"$dir\host.dwg`" /s `"$dir\t.scr`" /isolate pasbteste `"$dir\iso`"" -WorkingDirectory $dir -PassThru -NoNewWindow -RedirectStandardOutput "$dir\console.txt"
if (-not $p.WaitForExit($(if ($IfcReal) { 3600000 } else { 240000 }))) { $p.Kill(); Write-Host 'Tempo esgotado.' }
if (Test-Path "$dir\resultado.txt") { Get-Content "$dir\resultado.txt" -Encoding UTF8 | Out-Host } else { Get-Content "$dir\console.txt" -Encoding Unicode -Tail 40 | Out-Host; Write-Host "Pasta: $dir"; exit 1 }
$ok = (Get-Content "$dir\resultado.txt" -Tail 1) -match ', 0 falharam'
if ($ok) { Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue } else { Write-Host "Pasta: $dir"; exit 1 }
