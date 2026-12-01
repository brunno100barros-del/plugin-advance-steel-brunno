# Classe IFC definida pelo usuário (PASB_CLASSE_IFC)

Define a classe IFC4 com que uma peça sai na exportação. Exemplo: perfis que formam uma laje saem como `IfcSlab` (FLOOR) em vez de `IfcBeam`, e o visualizador (Trimble Connect, Navisworks, Solibri, Revit) passa a tratá-los como laje.

## Como usar
1. Selecione as peças (perfis, chapas, peças especiais). Pode selecionar antes ou depois de chamar o comando.
2. Clique em **PASB > IFC > Classe IFC**, ou digite `PASB_CLASSE_IFC`.
3. A janela abre com os **valores atuais** da seleção: a classe gravada pelo PASB ou, se a peça não tiver, a classe que a exportação usa por padrão (perfil → `IfcBeam BEAM`, chapa → `IfcPlate SHEET`, outras peças → `IfcBuildingElementProxy NOTDEFINED`; descrição vazia). A linha de cima diz quantas peças têm classe do PASB e qual é o padrão da exportação.
4. Escolha a classe e o tipo. Há atalhos para: **Laje** (`IfcSlab FLOOR`), **Viga de laje** (`IfcBeam JOIST`), **Terça** (`IfcMember PURLIN`) e **Pilar** (`IfcColumn COLUMN`).
5. A **descrição** (ObjectType) é opcional, por exemplo "Laje 1 - Nível +3,00". Se ficar vazia, o IFC usa o tipo do Advance Steel. Com o tipo `USERDEFINED`, a descrição é obrigatória (regra do IFC4).
6. **Aplicar** grava. **Voltar ao padrão** apaga a escolha das peças selecionadas. Ctrl+Z desfaz.

A escolha vale para a próxima exportação (`PASB_EXPORTAR_IFC` ou `pasb_export_ifc` do conector IA).

### Várias peças com valores diferentes (VAR)
Se as peças selecionadas têm valores diferentes num campo (classe, tipo ou descrição), o campo mostra **VAR**. Campo deixado em VAR mantém, ao aplicar, o valor de cada peça; só os campos trocados mudam. Exemplos:
- Classe e tipo em VAR, descrição "Nível +3,00": cada peça mantém classe e tipo e ganha a descrição.
- Atalho **Laje** com a descrição em VAR: todas viram `IfcSlab FLOOR` e cada uma mantém a descrição que tinha.
- Descrição apagada (vazia, não VAR): todas ficam sem descrição.

O tipo só oferece VAR quando o tipo de cada peça existe na classe escolhida (com a classe em VAR, a lista traz só os tipos comuns às classes das peças). Se a combinação não vale para alguma peça (ex.: `USERDEFINED` sem descrição), a janela diz qual é o erro e em quantas peças.

Peça cujo resultado fica igual ao padrão da exportação, sem descrição, fica **sem** XData (volta ao padrão e sai da lista abaixo). Peça que não muda não é regravada.

## Peças alteradas (lista)
**Peças alteradas…** na janela, **PASB > IFC > Peças com classe IFC** ou o comando `PASB_CLASSE_IFC_LISTA` abrem a lista de todas as peças do desenho com classe definida pelo PASB: handle, tipo da peça (ex.: `StraightBeam`, `Plate`), perfil ou espessura da chapa, classe, tipo e descrição. Clique no cabeçalho para ordenar; Ctrl, Shift e Ctrl+A selecionam várias linhas.
- **Selecionar no desenho** (ou duplo clique): fecha a lista, seleciona as peças (com grips) e aproxima a vista delas, inclusive em vista 3D.
- **Voltar ao padrão**: apaga o XData das linhas escolhidas e atualiza a lista. Ctrl+Z, depois de fechar, desfaz junto com o resto do comando.
- **Fechar**: aberta pela janela Classe IFC, volta a ela com os valores relidos (se alguma peça selecionada voltou ao padrão, a janela já mostra isso).

A lista lê todas as peças do desenho (só leitura, transação descartada); em modelos muito grandes pode levar alguns segundos.

## Onde fica gravado
Fica no XData do Advance Steel `PASB_CLASSE_IFC` de cada peça (`FilerObject.setXData`), como JSON em UTF-8:

```json
{"class":"IfcSlab","predefinedType":"FLOOR","objectType":"Laje 1"}
```

Esse XData não aparece nas propriedades do Advance Steel e não usa os User Attributes. Nenhuma outra propriedade da peça muda.

## O que muda no IFC
- Entidade e `PredefinedType` passam a ser os escolhidos. A geometria, o GlobalId, a Tag (handle) e todos os Psets continuam os mesmos.
- `ObjectType` recebe a descrição, ou o tipo do Advance Steel se a descrição estiver vazia.
- Na exportação completa, o Pset `AS_Origin` ganha `IfcClassOverride` (por exemplo, `IfcSlab.FLOOR (Laje 1)`), com a classe padrão na descrição.
- No relatório, a contagem por classe IFC usa a classe escolhida, e uma nota informa quantas peças foram trocadas.

## Classes oferecidas
Só entram classes IFC4 cujos atributos são exatamente GlobalId … Tag, PredefinedType: `IfcBeam`, `IfcColumn`, `IfcMember`, `IfcSlab`, `IfcPlate`, `IfcWall`, `IfcFooting`, `IfcRailing`, `IfcCovering`, `IfcDiscreteAccessory` e `IfcBuildingElementProxy`. A lista de tipos de cada classe está em `src/Pasb.Model/IfcOverride.cs`.

## Limites
- Só peças (`AtomicElement`). Ligações, soldas e parafusos são ignorados pelo comando. O exportador também não troca a classe de ligações, soldas e objetos internos.
- Cada perfil continua sendo um elemento separado: 10 perfis marcados como laje saem como 10 `IfcSlab`. Agrupá-los numa única laje (`IfcElementAssembly`) não faz parte desta versão.
- XData inválido ou de uma versão futura com classe desconhecida é ignorado: a peça sai com a classe padrão.
- Descrição com o texto literal "VAR" quando as peças tinham descrições diferentes é lida como VAR (manter); com uma descrição comum, "VAR" é gravado como texto.
- **Ainda não validado no Advance Steel:** gravação e leitura do XData pela API real, persistência ao salvar e reabrir o DWG, Ctrl+Z, e a lista (varredura do desenho, seleção com grips e zoom). Os testes automáticos cobrem o caminho JSON → modelo neutro → IFC, a classe padrão por categoria, a lógica de VAR e as duas janelas (fora do Advance Steel).
