# Conector IA (versão 0.16.0)

Com o Conector IA, um assistente de IA (Claude Code) **lê o modelo do Advance Steel, exporta IFC e, desde a 0.16.0, também modela**: cria, altera, move, copia e apaga peças, numera, muda a vista e roda C# na API do Advance Steel, tudo pelo próprio PASB. As ferramentas de edição foram portadas do AdvancedSteelMCP (licença MIT, ver `THIRD-PARTY-NOTICES.md`) e não precisam de Python nem de outro plugin.

## Ferramentas de edição (0.16.0)

Código em `src/Pasb.Diagnostics.AdvanceSteel/Edicao/`; catálogo em `src/Pasb.Bridge/ToolCatalog.Edit.cs`. Cada chamada de criação/alteração roda numa transação do Advance Steel e no contexto de comando: é **um passo de desfazer** (Ctrl+Z) e, se algo falhar, nada do pedido fica no modelo.

| Grupo | Ferramentas |
|---|---|
| Consulta | `pasb_overview`, `pasb_list_objects`, `pasb_get_objects`, `pasb_get_selection`, `pasb_model_summary`, `pasb_bill_of_materials` |
| Criação | `pasb_create_beam` (reta, curva, poligonal), `pasb_create_plate`, `pasb_create_bolts`, `pasb_create_anchors`, `pasb_create_weld` |
| Alteração | `pasb_set_properties`, `pasb_transform_objects`, `pasb_copy_objects`, `pasb_delete_objects` (destrutiva), `pasb_add_beam_feature`, `pasb_run_numbering` |
| Vista | `pasb_select_objects`, `pasb_set_view`, `pasb_capture_view` (devolve imagem), `pasb_send_command` (linha de comando/LISP) |
| Catálogo | `pasb_search_profiles`, `pasb_list_databases`, `pasb_db_query` (só SELECT) |
| API | `pasb_run_csharp` (C# com a API .NET completa; `dry_run` desfaz tudo), `pasb_api_help` |

- Uma ferramenta por vez (as leituras e as edições dividem a mesma fila).
- Se houver um comando do usuário em andamento, a edição é recusada com o nome do comando (peça Esc e tente de novo).
- `pasb_add_beam_feature`: no AS 2027, criar encurtamento pela API já derrubou o programa. Salve antes.

> Histórico: até a 0.15.x o conector era só de leitura, por decisão de projeto. A 0.16.0 acrescenta a edição a pedido do autor.

> Status: compilado e testado **fora** do Advance Steel (14 testes, incluindo um de ponta a ponta com o `Pasb.Mcp.exe` real e um Advance Steel simulado). **Ainda não testado dentro do Advance Steel.**

## Como funciona

```
Claude Code ──stdio (JSON-RPC 2.0 / MCP)──► Pasb.Mcp.exe ──TCP 127.0.0.1 + token──► Plugin PASB (dentro do Advance Steel)
                                                                                     └─ comando interno PASB_IA_EXECUTAR
                                                                                        (mesmo caminho validado do PASB_DIAG_ALL)
```

1. No Advance Steel, o botão **PASB > Conector IA** (comando `PASB_CONECTOR_IA`) liga a ponte local:
   - escuta **só em 127.0.0.1** (não aceita conexões de outros computadores), numa porta aleatória;
   - gera um **token aleatório** de 256 bits a cada vez que é ligada;
   - grava o arquivo de descoberta `%LOCALAPPDATA%\PASB\conector-ia.json` (porta + token). O arquivo é apagado ao desligar e ao fechar o Advance Steel. Ele contém o token: não compartilhe nem exiba.
2. O Claude Code inicia o `Pasb.Mcp.exe` (instalado em `Contents\Mcp` do bundle), que lê o arquivo de descoberta a cada chamada e repassa a ferramenta à ponte.
3. O plugin coloca cada leitura numa fila e dispara o comando interno `PASB_IA_EXECUTAR`. Ele roda no contexto de comando do AutoCAD, como o `PASB_DIAG_ALL` (transação descartada, `DBMOD` conferido). Se o usuário estiver no meio de um comando, o pedido **espera**: o comando do usuário nunca é cancelado.
4. Clicar de novo no botão desliga a ponte.

## Ferramentas de leitura (lista fechada)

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

## Instalação

1. Feche o Advance Steel **e** o Claude Code. O instalador recusa se o `Pasb.Mcp.exe` estiver em uso.
2. `Instalar-PASB.cmd` (monta e instala o bundle 0.5.0).
3. **Uma vez:** `Registrar-Conector-IA.cmd`. Ele grava a entrada `mcpServers.pasb` em `~\.claude.json`, a configuração de usuário do Claude Code:
   - altera **só** a entrada `pasb` e preserva o resto do arquivo;
   - faz antes uma cópia de segurança `~\.claude.json.pasb-backup-<data-hora>`;
   - se o arquivo não for um JSON válido, não altera nada.
4. Abra o Claude Code: o servidor `pasb` aparece com as 4 ferramentas.
5. No Advance Steel, abra o desenho e clique em **PASB > Conector IA**.

Para remover o registro: `Remover-Conector-IA.cmd`.

## Teste dentro do Advance Steel (roteiro)

1. Use uma **cópia** do DWG de teste.
2. Ligue o Conector IA. O botão fica verde e mostra "(ligado)".
3. Peça ao Claude: `pasb_status`, depois `pasb_read_model`, `pasb_get_object` com um handle da lista e `pasb_export_ifc` para uma pasta de teste.
4. Confira `DBMOD` (deve continuar igual) e feche o desenho **sem salvar**.

## Limitações conhecidas

- Uma leitura por vez. Um segundo pedido simultâneo recebe "outro pedido em andamento".
- Tempo máximo por pedido: 10 minutos.
- Exportação por seleção não está disponível pelo conector, porque exigiria clicar no modelo. O conector exporta sempre o modelo inteiro, filtrado por tipo de objeto.
- As ferramentas de leitura (`pasb_read_model`, `pasb_get_object`...) continuam passando pela verificação de integridade (DBMOD). As de edição alteram o desenho de propósito: o DBMOD muda e o desenho precisa ser salvo pelo usuário (ou por `pasb_send_command` com `_.QSAVE`).
- O instalador `.exe` oferece registrar o Conector IA no Claude Code quando encontra `~\.claude.json`.
