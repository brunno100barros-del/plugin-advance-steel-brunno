# Classe IFC definida pelo usuário (PASB_CLASSE_IFC)

Define a classe IFC4 com que uma peça sai na exportação. Exemplo: perfis que formam uma laje saem como `IfcSlab` (FLOOR) em vez de `IfcBeam`, e o visualizador (Trimble Connect, Navisworks, Solibri, Revit) passa a tratá-los como laje.

## Como usar
1. Selecione as peças (perfis, chapas, peças especiais). Pode selecionar antes ou depois de chamar o comando.
2. Clique em **PASB > IFC > Classe IFC**, ou digite `PASB_CLASSE_IFC`.
3. Na janela, escolha a classe e o tipo. Há atalhos para: **Laje** (`IfcSlab FLOOR`), **Viga de laje** (`IfcBeam JOIST`), **Terça** (`IfcMember PURLIN`) e **Pilar** (`IfcColumn COLUMN`).
4. A **descrição** (ObjectType) é opcional, por exemplo "Laje 1 - Nível +3,00". Se ficar vazia, o IFC usa o tipo do Advance Steel. Com o tipo `USERDEFINED`, a descrição é obrigatória (regra do IFC4).
5. **Aplicar** grava. **Voltar ao padrão** apaga a escolha das peças selecionadas. Ctrl+Z desfaz.

A escolha vale para a próxima exportação (`PASB_EXPORTAR_IFC` ou `pasb_export_ifc` do conector IA).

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
- **Ainda não validado no Advance Steel:** gravação e leitura do XData pela API real, persistência ao salvar e reabrir o DWG, e Ctrl+Z. Os testes automáticos cobrem só o caminho JSON → modelo neutro → IFC.
