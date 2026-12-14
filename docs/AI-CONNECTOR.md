# Conector IA (versão 0.18.3)

Com o Conector IA, um assistente de IA (Claude Code) **lê o modelo do Advance Steel, exporta IFC e modela pelo próprio PASB**. Desde a 0.16.0 as ferramentas de modelagem do AdvancedSteelMCP (`advsteel_*`) estão **embutidas** no PASB (`Contents\Pasb.Steel.dll`, código MIT, ver THIRD-PARTY-NOTICES.md): basta o servidor `pasb`; o `advance-steel-mcp` separado (Python) não é mais necessário.

> Status: compilado e testado **fora** do Advance Steel (14 testes, incluindo um de ponta a ponta com o `Pasb.Mcp.exe` real e um Advance Steel simulado). **Ainda não testado dentro do Advance Steel.**

## Como funciona

```
Claude Code ──stdio (JSON-RPC 2.0 / MCP)──► Pasb.Mcp.exe ──TCP 127.0.0.1 + token──► Plugin PASB (dentro do Advance Steel)
                                                                                     └─ comando interno PASB_IA_EXECUTAR
                                                                                        (mesmo caminho validado do PASB_DIAG_ALL)
                                                                                     └─ advsteel_*: Pasb.Steel.dll (SteelHost)
                                                                                        (contexto de comando, uma transação, um passo de desfazer)
```

1. No Advance Steel, o botão **PASB > Conector IA** (comando `PASB_CONECTOR_IA`) liga a ponte local:
   - escuta **só em 127.0.0.1** (não aceita conexões de outros computadores), numa porta aleatória;
   - gera um **token aleatório** de 256 bits a cada vez que é ligada;
   - grava o arquivo de descoberta `%LOCALAPPDATA%\PASB\conector-ia.json` (porta + token). O arquivo é apagado ao desligar e ao fechar o Advance Steel. Ele contém o token: não compartilhe nem exiba.
2. O Claude Code inicia o `Pasb.Mcp.exe` (instalado em `Contents\Mcp` do bundle), que lê o arquivo de descoberta a cada chamada e repassa a ferramenta à ponte.
3. O plugin coloca cada leitura numa fila e dispara o comando interno `PASB_IA_EXECUTAR`. Ele roda no contexto de comando do AutoCAD, como o `PASB_DIAG_ALL` (transação descartada, `DBMOD` conferido). Se o usuário estiver no meio de um comando, o pedido **espera**: o comando do usuário nunca é cancelado.
4. Clicar de novo no botão desliga a ponte.

## Ferramentas (lista fechada)

| Ferramenta | O que faz | Altera algo? |
|---|---|---|
| `pasb_status` | Versão do plugin, desenho ativo, unidade | Não |
| `pasb_read_model` | Lê todos os objetos; devolve contagens por classe e categoria e uma lista (handle, classe, categoria, perfil, material...) | Não |
| `pasb_get_object` | Todas as propriedades de um objeto pelo handle, com valor bruto, valor normalizado (SI) e situação de leitura, mais a geometria | Não |
| `pasb_material_list` | Lista de material agrupada (perfis por comprimento de corte, chapas, parafusos) com peso e pintura; vigas compostas não somadas | Não |
| `pasb_export_ifc` | Exporta o modelo inteiro para IFC4 com georreferência opcional (SIRGAS/UTM ou X,Y,Z; unidade m ou mm) | Só grava o `.ifc` e o `.report.json` |

- O plugin **recusa** qualquer método fora da lista, e o servidor MCP também.
- `pasb_export_ifc` **não sobrescreve** arquivo existente sem `overwrite=true`. Exige caminho completo e recusa parâmetros desconhecidos. Os campos omitidos vêm da última configuração da janela "Exportar IFC", que não é alterada.
- Se a verificação de integridade (`DBMOD`/descarte) falhar, a ferramenta devolve erro e pede para fechar o desenho **sem salvar**, como os comandos manuais.
- Cada leitura grava a saída de auditoria em `Documentos\PASB-Diagnostics\<data-hora>\`.

## Ferramentas de modelagem (`advsteel_*`, desde 0.16.0)

Mesmos nomes, parâmetros e respostas do AdvancedSteelMCP, então skills e prompts escritos para o `advance-steel-mcp` funcionam com o `pasb`.

| Grupo | Ferramentas |
|---|---|
| Consulta | `advsteel_status`, `advsteel_list_objects`, `advsteel_get_objects`, `advsteel_get_selection`, `advsteel_model_summary`, `advsteel_bill_of_materials` |
| Criação | `advsteel_create_beam`, `advsteel_create_plate`, `advsteel_create_bolts`, `advsteel_create_anchors`, `advsteel_create_weld` |
| Alteração | `advsteel_set_properties`, `advsteel_transform_objects`, `advsteel_copy_objects`, `advsteel_delete_objects` (destrutiva), `advsteel_add_beam_feature`, `advsteel_run_numbering` |
| Vista | `advsteel_select_objects`, `advsteel_set_view`, `advsteel_capture_view` (devolve imagem PNG), `advsteel_send_command` |
| Folha de detalhe | `advsteel_read_sheet_view` (lista detalhes e cotas da prancha), `advsteel_dimension_sheet` (cota nativa do Advance Steel) |
| Catálogo | `advsteel_search_profiles`, `advsteel_list_databases`, `advsteel_db_query` (só SELECT) |
| API livre | `advsteel_run_csharp` (destrutiva; `dry_run` desfaz tudo), `advsteel_api_help`, `advsteel_reload_plugin` |

- **Desde a 0.16.2** cada uma também existe com o nome `pasb_*` (`pasb_create_beam`, `pasb_set_properties`, `pasb_delete_objects`...), os nomes usados por uma versão 0.16.0 paralela. O apelido usa o mesmo motor e o mesmo schema; `pasb_overview` = `advsteel_status`. Não há apelido para `status` (o `pasb_status` é a ferramenta de leitura do PASB) nem para `reload_plugin`.
- **Cotas na folha (desde 0.18.0):** com a prancha (aba de layout do .dwg de detalhe) aberta, `advsteel_read_sheet_view` lista os detalhes (`ASTXDETAIL`) e as cotas da folha (na 0.18.0 e 0.18.1 também lia eixos e vértices; retirado na 0.18.2, ver abaixo). `advsteel_dimension_sheet` roda o comando "Linear" da faixa Legendas e cotas (`_AstM16CommDetAddUCSLinearDim`) por `Editor.Command`, sem mouse: o ponto `pick` (padrão: o primeiro ponto) escolhe a vista, 2 pontos fazem uma cota e mais pontos uma cadeia. Os pontos precisam ser vértices ou pontas de eixo **exatos** (ponto no meio de uma linha não é aceito). Devolve os handles criados (lista vazia = nada criado) e os avisos do Advance Steel, por exemplo "Nem todos os pontos foram reconhecidos". Não há API .NET pública para criar a `ASTXDIMLINE`, por isso o comando.
- **Leitura das vistas retirada (0.18.2):** a 0.18.0 e a 0.18.1 explodiam o detalhe (`ASTXDETAIL`) para ler eixos e vértices; isso derrubou o Advance Steel com erro fatal duas vezes, inclusive com todas as cotas íntegras (a checagem de cotas quebradas da 0.18.1 não resolveu). Desde a 0.18.2 `advsteel_read_sheet_view` só lista os detalhes e as cotas (com `broken_dimensions`), sem explodir nada; os pontos das cotas precisam vir de coordenadas conhecidas da folha. `advsteel_dimension_sheet erase=[...]` continua apagando só cotas (`ASTXDIMLINE`).
- **Cotas que sumiam ao atualizar (0.18.3):** o Advance Steel só reconhece os pontos que estão visíveis na tela durante o comando; os outros entram na cota com o aviso "Nem todos os pontos foram reconhecidos" e somem no "Atualizar detalhes" (a cota inteira some se sobrar menos de 2). A 0.18.2 dava zoom de 6 unidades no clique e deixava os pontos distantes fora da tela. Agora o clique continua com zoom fechado (escolher a vista), e logo depois um `'_.ZOOM` transparente mostra todos os pontos e a linha de cota. Se o clique não escolher a vista de primeira, o Advance Steel usa os pontos seguintes como novas tentativas: a ferramenta detecta, apaga o que saiu e pede outro `pick` (na borda de uma peça, longe de cruzamentos e eixos). Canto da caixa de um perfil U não é vértice reconhecido; ponta de eixo e canto de banzo retangular são.
- O plugin carrega o `Pasb.Steel.dll` dos bytes, num contexto próprio, no primeiro uso. O Roslyn do `run_csharp` vem da pasta do AutoCAD e não conflita com o do Advance Steel. `advsteel_reload_plugin` recarrega a DLL sem reiniciar.
- As de criação/alteração rodam no contexto de comando, numa transação: **um passo de desfazer** por chamada, e um erro desfaz a chamada inteira.
- Se houver um comando do usuário em andamento, a ferramenta recusa ("ocupado com o comando ...") em vez de esperar.
- Tempo máximo: 10 min (numeração: 30 min). Uma chamada por vez, junto com as `pasb_*`.

## Instalação

1. Feche o Advance Steel **e** o Claude Code. O instalador recusa se o `Pasb.Mcp.exe` estiver em uso.
2. `Instalar-PASB.cmd` (monta e instala o bundle 0.5.0).
3. **Uma vez:** `Registrar-Conector-IA.cmd`. Ele grava a entrada `mcpServers.pasb` em `~\.claude.json`, a configuração de usuário do Claude Code:
   - altera **só** a entrada `pasb` e preserva o resto do arquivo;
   - faz antes uma cópia de segurança `~\.claude.json.pasb-backup-<data-hora>`;
   - se o arquivo não for um JSON válido, não altera nada.
4. Abra o Claude Code: o servidor `pasb` aparece com as 5 ferramentas de leitura `pasb_*`, as 29 `advsteel_*` e os 28 apelidos `pasb_*` de modelagem. Se o `advance-steel-mcp` antigo também estiver registrado, as ferramentas ficam duplicadas: pode remover o antigo.
5. No Advance Steel, abra o desenho e clique em **PASB > Conector IA**.

Para remover o registro: `Remover-Conector-IA.cmd`.

## Teste dentro do Advance Steel (roteiro)

1. Use uma **cópia** do DWG de teste.
2. Ligue o Conector IA. O botão fica verde e mostra "(ligado)".
3. Peça ao Claude: `pasb_status`, depois `pasb_read_model`, `pasb_get_object` com um handle da lista e `pasb_export_ifc` para uma pasta de teste.
4. Confira `DBMOD` (deve continuar igual) e feche o desenho **sem salvar**.

## Limitações conhecidas

- Uma leitura por vez. Um segundo pedido simultâneo recebe "outro pedido em andamento".
- Tempo máximo por pedido: 10 minutos (`advsteel_run_numbering`: 30).
- Exportação por seleção não está disponível pelo conector, porque exigiria clicar no modelo. O conector exporta sempre o modelo inteiro, filtrado por tipo de objeto.
- As 5 `pasb_*` de leitura (`pasb_status`, `pasb_read_model`, `pasb_get_object`, `pasb_material_list`, `pasb_export_ifc`) continuam somente leitura. As de escrita são as `advsteel_*` e seus apelidos `pasb_*`.
