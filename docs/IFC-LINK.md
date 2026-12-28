# IFC vinculado (0.20.2)

O botão **PASB > IFC > IFCs vinculados** (comando `PASB_VINCULAR_IFC`) liga um ou mais arquivos IFC ao desenho, no molde do **Gerenciar vínculos** do Revit. Cada IFC vira um DWG 3D, inserido como referência (Xref) na origem **0,0,0**. Quando um IFC muda, o PASB avisa e atualiza com um clique, sempre no mesmo lugar.

```
arquitetura.ifc ──(Pasb.IfcImport.exe)──► <desenho>_IFC\arquitetura.ifc.dwg ──(Xref em 0,0,0)──► desenho do Advance Steel
```

## Uso

1. Salve o desenho. O DWG convertido fica numa pasta `<desenho>_IFC`, ao lado dele.
2. **IFCs vinculados > Adicionar IFCs...** e escolha um ou mais arquivos (Ctrl ou Shift).
3. Quando um IFC for alterado, aparece um aviso no canto da tela: **Atualizar agora**, **Ver vínculos** ou **Depois**. O botão da faixa fica marcado com a quantidade de IFCs a atualizar.

| Botão | O que faz |
|---|---|
| **Atualizar** / **Atualizar todos** | Converte de novo e recarrega a referência (comando direto, só os que mudaram: `PASB_ATUALIZAR_IFC`) |
| **▼** ao lado do nome, clique duplo na linha ou **Níveis e tipos...** | Escolhe os níveis e tipos do IFC que aparecem no desenho |
| **Trocar arquivo...** | Aponta o vínculo para outro IFC (ex.: R03 → R04), na mesma posição |
| **Descarregar** / **Carregar** | Esconde ou mostra o IFC sem perder o vínculo |
| **Desvincular** | Tira a referência do desenho; o IFC e o DWG convertido continuam no disco |

As opções (malhas ou sólidos, layers, cores, posição) valem para os próximos vínculos. Cada vínculo guarda as suas.

## Níveis e tipos

Cada IFC tem a sua escolha, com as mesmas listas da janela Importar IFC. Uma peça aparece quando o **nível** e o **tipo** dela estão marcados. IFCs com algo oculto ficam marcados como **(parcial)** na lista.

- As peças ocultas ficam invisíveis no DWG auxiliar. O IFC não é lido de novo e as layers não mudam.
- A escolha fica gravada no desenho e continua valendo nas atualizações. Um nível ou tipo **novo** no IFC aparece.
- Níveis com o mesmo nome são tratados como um só. Aplicar num IFC descarregado também o carrega.
- Nos vínculos da 0.19, a lista vem do DWG auxiliar e a cota só aparece depois da próxima atualização.

## Posição

- **Origem do IFC no 0,0,0 do desenho (padrão):** as coordenadas do IFC são usadas como estão. É o "origem para origem" do Revit.
- **Local do IFC (IfcSite) no 0,0,0 do desenho:** para IFCs em coordenadas de obra (UTM). A posição do local é guardada no primeiro vínculo e **não é recalculada** nas atualizações. Os próximos IFCs do mesmo projeto usam a mesma posição, para continuarem encaixados.
- **Georreferência da exportação IFC deste desenho:** para IFCs em coordenadas de obra. Usa ao contrário o ponto base, as coordenadas reais e o ângulo da última exportação IFC do PASB, e o IFC cai no lugar dele em relação ao seu modelo. Só aparece se a última exportação foi deste desenho (o arquivo de saída tem o mesmo nome).
- Se o IFC estiver a mais de 16 km da origem, o PASB pergunta se deve usar a georreferência ou, sem ela, o local do IFC.
- **Local ou georreferência?** O local põe a origem do projeto do Revit no 0,0,0 do desenho. A georreferência encaixa o IFC no ponto usado na exportação do PASB. Cada projetista pode exportar com um local diferente, até no mesmo projeto: misturar as duas opções pode desencontrar os arquivos.
- A referência movida por engano aparece como **Fora do lugar** e volta para 0,0,0 na próxima atualização.
- Se a maior parte das peças conhecidas (mesmo GlobalId) andou desde a versão anterior, o PASB atualiza e avisa quantos metros: sinal de que o IFC foi exportado com outra origem.

A importação comum (`PASB_IMPORTAR_IFC`) usa o ajuste de coordenadas da xBIM, que traz o modelo para perto da origem conforme o conteúdo do arquivo. O vínculo não usa esse ajuste, porque ele poderia mudar de uma revisão para outra.

## Como a mudança é percebida

A cada 3 segundos, em segundo plano, o PASB confere o tamanho e a data dos IFCs do desenho ativo. Se algo mudou, espera a gravação terminar e compara o conteúdo (SHA-256): só a data diferente não gera aviso. A conferência também vale ao abrir o desenho. É uma consulta periódica, e não um `FileSystemWatcher`, porque unidades de rede nem sempre enviam os eventos.

O aviso não cancela o comando em andamento: **Atualizar agora** espera o desenho ficar livre.

## Detalhes

- **DWG do projeto leve:** a geometria do IFC fica no DWG auxiliar. As peças do Advance Steel e os objetos do usuário não são alterados.
- **Rede e outros computadores:** o vínculo guarda o caminho completo e o relativo ao desenho. Se o DWG auxiliar estiver aberto em outro computador, a atualização usa outro nome de arquivo.
- **Desenho salvo em outra pasta:** o DWG auxiliar aparece como ausente, e **Atualizar** o gera na pasta nova.
- **Erro num IFC** não impede os outros e mantém a versão anterior na tela.
- **Queda do motor geométrico:** em arquivos grandes o OpenCascade pode cair no modo paralelo. O PASB repete a conversão sozinho com uma thread, mais lenta.
- **Vista ativa:** depois de cada operação, e enquanto há vínculos no desenho, o PASB confere se a vista ativa ainda existe. Se não existir, avisa e registra a etapa em `%LOCALAPPDATA%\PASB\inicio.log`: nessa situação o AutoCAD fecha com `ERRO FATAL e0434352h`.
- **Layers** aparecem como `IFC_<arquivo>|IFC_<nível>`, e o congelar/cor de cada uma pode ser mudado no desenho (VISRETAIN = 1).
- Dados do vínculo: dicionário `PASB_IFC_LINKS` do desenho.

## Correção na 0.20.2: erro fatal depois de vincular

Da 0.19.0 à 0.20.1, o Advance Steel podia fechar com `ERRO FATAL: Unhandled e0434352h Exception` algum tempo depois de vincular, atualizar ou ocultar itens de um IFC. O DWG auxiliar era gravado como desenho de trabalho, e o editor adotava a vista ativa dele; com o auxiliar descartado, a vista deixava de existir. Agora o desenho do usuário volta a ser o de trabalho antes da gravação, e um teste confere a vista ativa.

## Limitações

- A atualização refaz o IFC inteiro; ainda não há atualização só das peças que mudaram.
- Todas as peças do IFC são convertidas, inclusive as ocultas.

## Testes

- `tests\Pasb.IfcImport.Tests`: coordenadas reais, local em UTM girado, mudança de origem, versão do arquivo e caminhos.
- `tests\Pasb.Ui.Tests`: janela e textos do aviso.
- `tests\Pasb.IfcLink.AcadTests\Run-AcadTests.ps1`: DWG auxiliar, Xref, atualização, níveis e tipos ocultos, queda do leitor, arquivo travado, referência movida, salvar e reabrir, no motor do AutoCAD 2027 (accoreconsole). Com `-IfcReal <arquivo>`, mede tempos e tamanhos de um IFC real.
