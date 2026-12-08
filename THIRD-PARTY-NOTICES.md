# Componentes de terceiros

O PASB é código próprio, exceto as ferramentas de modelagem do Conector IA (abaixo). A **importação de IFC** (`Contents\IfcImport\Pasb.IfcImport.exe`, um programa separado que roda fora do AutoCAD) usa bibliotecas de terceiros, distribuídas **sem modificação**:

| Componente | Versão | Licença | Código-fonte |
|---|---|---|---|
| xBIM Essentials (Xbim.Common, Xbim.Ifc, Xbim.Ifc2x3, Xbim.Ifc4, Xbim.Ifc4x3, Xbim.IO.*) | 6.1.605 | CDDL-1.0 | <https://github.com/xBimTeam/XbimEssentials> |
| xBIM Geometry (Xbim.Geometry.*, Xbim.ModelGeometry.Scene, Xbim.Tessellator) | 6.3.891-netcore | CDDL-1.0 | <https://github.com/xBimTeam/XbimGeometry> |
| Open CASCADE Technology (Xbim.Geometry.Occt) | 7.8.1 | LGPL-2.1 com a exceção OCCT 1.0 | <https://dev.opencascade.org/> |
| Dependências Microsoft.Extensions.* trazidas pela xBIM | conforme o pacote | MIT | <https://github.com/dotnet/runtime> |

- **CDDL-1.0**: <https://opensource.org/license/cddl-1-0>. Os arquivos da xBIM não foram alterados. O código-fonte está nos links acima.
- **LGPL-2.1 com exceção OCCT**: <https://dev.opencascade.org/resources/licensing>. A biblioteca é usada como DLL dinâmica, sem modificação, e pode ser substituída por outra versão compatível na pasta `Contents\IfcImport`.

## Ferramentas de modelagem do Conector IA (Contents\Pasb.Steel.dll)

O código de src/Pasb.Steel (ferramentas dvsteel_*) foi copiado do **AdvancedSteelMCP** (<https://github.com/Shame625/AdvancedSteelMCP>, pasta plugin/Core) e adaptado (namespace, carregamento pelo plugin PASB, mensagens). As descrições e os schemas das ferramentas em src/Pasb.Bridge/ToolCatalog.Steel.cs vêm do server/server.py do mesmo projeto. Licença MIT:

```
MIT License

Copyright (c) 2026 Shame625

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

O restante do plugin (exportação IFC, leitura do Advance Steel, listas, Conector IA, janelas) não usa bibliotecas de terceiros.

## Código de terceiros incorporado: ferramentas de edição do Conector IA

As ferramentas de edição do Conector IA (`src/Pasb.Diagnostics.AdvanceSteel/Edicao/`: criar vigas, chapas, parafusos, chumbadores e soldas; alterar, mover, copiar e apagar; numeração; vistas; catálogos; scripts C#) foram **portadas e adaptadas** do projeto **AdvancedSteelMCP** (<https://github.com/Shame625/AdvancedSteelMCP>), sob a licença MIT abaixo. Usam apenas DLLs que já vêm com o AutoCAD/Advance Steel 2027 (System.Data.SqlClient e Microsoft.CodeAnalysis), sem distribuí-las.

```
MIT License

Copyright (c) 2026 Shame625

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
