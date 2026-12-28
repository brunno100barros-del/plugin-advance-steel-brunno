# Importação de IFC (versão 0.8.0)

O botão **PASB > Importar IFC** (comando `PASB_IMPORTAR_IFC`) traz para o desenho a geometria de **qualquer IFC** (Revit, Tekla, ArchiCAD, TQS, Eberick...), separada por **nível**, com uma **cor para cada nível**.

> Status: leitor e janela testados fora do Advance Steel (7 testes de importação com um IFC sintético de 3 níveis, mais o teste da janela). O desenho dentro do Advance Steel (sólidos, malhas, blocos, layers) **ainda não foi testado no programa**.

## Como funciona

```
Janela (níveis, tipos, opções) ──► Pasb.IfcImport.exe (xBIM + OpenCascade, FORA do AutoCAD) ──► malhas trianguladas ──► plugin desenha
```

- A leitura e a triangulação são feitas pela biblioteca **xBIM** num **programa separado**. Se o motor geométrico falhar num IFC problemático, o Advance Steel não cai, e as bibliotecas da xBIM não entram em conflito com as do AutoCAD.
- O plugin só desenha: `SubDMesh` (malha) ou `Solid3d`, que é a malha convertida em sólido.
- A importação inteira é **uma única operação**: **Ctrl+Z** desfaz tudo.
- Cada objeto importado guarda, em XData `PASB_IFC`, o tipo IFC, o GlobalId, o nome e o nível de origem.

## Janela

| Área | Opções |
|---|---|
| **Conteúdo do arquivo** | Resumo (schema, projeto, nº de níveis e elementos) |
| **Níveis** | Lista dos `IfcBuildingStorey` em ordem de cota, com cota (m), nº de elementos e **cor**. Clique na cor para trocar (abre a paleta do AutoCAD). As cores ficam guardadas pelo nome do nível. Elementos fora de pavimentos aparecem em "Sem nível" |
| **Tipos** | Classes IFC com nome em português e quantidade; desmarque o que não quiser |
| **Geometria** | **Solid3d** (plota e cota, mais lento e pesado) ou **Mesh** (muito mais rápido, só referência). "Importar falhas como mesh": o que não virar sólido entra como malha |
| **Blocos** | Peças com a mesma geometria (montantes, esquadrias, parafusos) viram **um bloco** com várias inserções: o DWG fica menor. Para detalhar no Advance Steel, explodir antes (`EXPLODIR`) |
| **Layers** | Por tipo IFC (`IFC_Pilares`...), por layer do IFC (`IFC_S-COLUMN`...; sem layer, usa o tipo), **por nível** (`IFC_Terreo`...; padrão) ou tudo numa layer |
| **Cores** | Originais do IFC (RGB e transparência), **por nível** (padrão) ou cor única (ACI). Com "por nível" + layers por nível, a cor vai na layer e os objetos ficam "ByLayer" |
| **Avançado** | Incluir aberturas (`IfcOpeningElement`) e espaços (`IfcSpace`), desligados por padrão |

As opções ficam guardadas em `%APPDATA%\PASB\import-settings.json`.

## Progresso (0.8.1)

- **Leitura do arquivo** (ao clicar em Abrir...): a janela mostra uma barra com porcentagem, etapa e tempo decorrido. O relógio continua andando mesmo quando a porcentagem para numa etapa demorada, então dá para ver que não travou. Cancelar na janela encerra a leitura.
- **Importação**: uma janela de progresso mostra a etapa (lendo o arquivo, gerando a geometria das peças, peças repetidas, aberturas e recortes, posicionando, desenhando N de M), a porcentagem e o tempo. O botão **Cancelar** encerra o leitor ou descarta a transação, e **nada** é desenhado.
- O IFC é sempre lido **em memória**. O banco temporário em disco que a xBIM usa para arquivos grandes é muito mais lento.
- As etapas internas da xBIM, que reiniciam em 0% a cada fase, são combinadas numa porcentagem que **só avança**; há um teste automático que garante isso.

## Como o nível de cada elemento é encontrado

Para cada elemento, o leitor sobe pela hierarquia do IFC até achar um `IfcBuildingStorey`. Ele segue, nesta ordem: a contenção espacial (`IfcRelContainedInSpatialStructure`, que no IFC4 vale para qualquer produto, inclusive `IfcSpace`), o hospedeiro de uma abertura (`IfcRelVoidsElement`) e a agregação, no caso de peças de um conjunto (`IfcRelAggregates`). Se não encontrar nenhum, o elemento vai para "Sem nível".

## Unidades e posição

- O IFC é convertido para metros pelas unidades declaradas no próprio IFC, e depois para as unidades do desenho (`INSUNITS`).
- A xBIM **aproxima o modelo da origem** quando o IFC tem um deslocamento comum a todas as peças (ex.: local em UTM). Para manter as coordenadas do IFC e a mesma posição entre revisões, use o [IFC vinculado](IFC-LINK.md).

## Correção na 0.14.0: "o desenho não aparece"

Até a 0.13.1, um erro em **uma** peça descartava a importação inteira. No IFC do SESI, 13 vigas vinham com os eixos levemente tortos (resíduo numérico, produto escalar até 3·10⁻⁵). O AutoCAD recusa essa matriz em sólidos e blocos (`eCannotScaleNonUniformly`), então nada era desenhado.

Agora:
- matrizes quase ortogonais são **ortonormalizadas** antes de posicionar (desvio até 0,1 %);
- distorção real (escala não uniforme) é aplicada **direto nos vértices**, sem bloco;
- cada peça é isolada: se uma falhar, as outras entram, e o resumo informa quantas falharam e o primeiro erro;
- ao final, **ZOOM Extensão**, para a estrutura aparecer mesmo num desenho novo.

## Correção na 0.14.3: "Processing halted due to model error"

A xBIM interrompe o modelo **inteiro** na primeira peça cujo sólido o OpenCascade não consegue montar. A mensagem era só "Processing halted due to model error, see logs", sem log, e nenhum filtro de tipo ou nível evitava o erro: a geometria é gerada para o modelo todo antes do filtro.

No IFC de arquitetura do SESI (Revit, IFC2X3), duas paredes baixas tinham um recorte (`IfcBooleanClippingResult` com `IfcPolygonalBoundedHalfSpace`) cujo contorno trazia um arco com o centro errado: as pontas do arco caíam a ~1,36 m dos segmentos vizinhos, o contorno não fechava (`Segments are not contiguous`) e a importação toda falhava.

Agora, só na cópia em memória (o arquivo IFC não é alterado):
- **arco de contorno de recorte que não fecha** com os vizinhos (folga maior que 1 mm) é trocado por uma **reta** entre o fim do segmento anterior e o início do seguinte; a peça entra **com** o recorte. Nas paredes do SESI o arco tinha 64 mm de corda, e a reta desvia ~0,3 mm;
- se um recorte **ainda** não tiver solução, a peça entra **sem esse recorte** (o booleano é trocado pelo primeiro operando) e a geometria é refeita, até 20 vezes;
- os dois casos viram **aviso** na linha de comando, com o tipo, o nome e o GUID da peça;
- o log da xBIM (avisos e erros) é gravado em `%LOCALAPPDATA%\PASB\ifc-import.log`, refeito a cada importação.

## Limitações conhecidas

- **Solid3d** a partir de malha: o AutoCAD só converte malhas fechadas. Peças abertas ou com faces soltas entram como malha (opção ligada por padrão) e são contadas no resumo da linha de comando.
- Os objetos importados são **objetos do AutoCAD**, não peças do Advance Steel: não entram na numeração nem nas listas.
- Arquivos muito grandes (centenas de MB) podem levar minutos no modo Solid3d. Prefira Mesh para referência.
- A xBIM usada (`Xbim.Geometry 6.3.891-netcore`) é uma versão de pré-lançamento.

## Componentes de terceiros

xBIM (CDDL-1.0) e OpenCascade (LGPL-2.1 com exceção OCCT), sem modificação, apenas no `Contents\IfcImport`. Ver [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md). O plugin montado passou de ~0,5 MB para ~60 MB.

## Testes

`tests\Pasb.IfcImport.Tests` roda o `Pasb.IfcImport.exe` compilado no IFC sintético `fixtures\niveis.ifc`, gerado por `fixtures\gera_ifc_niveis.py`: 3 níveis, pilares, vigas, lajes, montantes repetidos (`IfcMappedItem`), aberturas e espaços. O teste confere:
- os níveis e as cotas;
- os tipos;
- as layers do IFC;
- as posições em metros;
- as cores;
- o compartilhamento de geometria;
- os filtros por nível e por tipo;
- o formato binário;
- o IFC `fixtures\recorte_quebrado.ifc` (duas paredes com recorte quebrado: arco errado é reparado, contorno aberto entra sem recorte) importa sem interromper.

## Correção na 0.20.0: IFC4X3 e queda do leitor

Uma arquitetura (Revit 2026, **IFC4X3**, 530 MB) era recusada com "Processing halted due to model error": as correções da 0.14.3 ignoravam esse esquema. Agora valem para IFC2X3, IFC4 e IFC4X3, e também para folgas menores que 1 mm em trechos de até 10 mm.

No mesmo arquivo, o motor geométrico caiu às vezes no modo paralelo (`0xC0000005`, `0xC0000374`) e nunca com uma thread. Quando o leitor cai, o PASB repete a conversão sozinho com uma thread: 109 s em vez de 50 s nesse arquivo.
