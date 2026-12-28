<div align="center">

# 🏗️ Plugin Advance Steel — Brunno

**Do modelo estrutural ao IFC4 georreferenciado, sem perder nenhuma propriedade.**

Plugin independente para **Autodesk Advance Steel 2027** que extrai o modelo via [AdvancedSteelMCP](https://github.com/Shame625/AdvancedSteelMCP) e gera um **IFC4 próprio**, posicionado em **SIRGAS 2000 / UTM**.

![Status](https://img.shields.io/badge/status-em%20desenvolvimento-orange?style=for-the-badge)
![Advance Steel](https://img.shields.io/badge/Advance%20Steel-2027-0696D7?style=for-the-badge&logo=autodesk&logoColor=white)
![.NET](https://img.shields.io/badge/.NET-10-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)
![IFC](https://img.shields.io/badge/IFC-4-2E7D32?style=for-the-badge)
![SIRGAS](https://img.shields.io/badge/SIRGAS%202000-UTM-009C3B?style=for-the-badge)

[Visão geral](#-visão-geral) •
[Arquitetura](#-arquitetura) •
[Roadmap](#-roadmap) •
[Documentação](#-documentação)

</div>

---

## ⬇️ Instalar

- **Baixar o instalador (um arquivo só, recomendado):** [PASB-Instalador-0.20.2.exe](https://github.com/brunno100barros-del/plugin-advance-steel-brunno/raw/main/release/PASB-Instalador-0.20.2.exe): baixe e dê dois cliques.
- **Ou o pacote .zip:** [PASB-0.20.2.zip](https://github.com/brunno100barros-del/plugin-advance-steel-brunno/raw/main/release/PASB-0.20.2.zip) (ou a pasta [`release/`](release/), sempre com a versão mais recente)
- **Guia de instalação:** [INSTALACAO.md](INSTALACAO.md)

Não precisa compilar. Feche o Advance Steel antes. Com o **.exe**, é só executar. Com o **.zip**, extraia o zip inteiro e dê dois cliques em `Instalar-PASB.cmd`.

Em cada computador:
- O plugin é instalado só para o seu usuário, sem administrador.
- As ligações nativas (**Contraventamento em X** e **Sistema antidobra**) são registradas pelo próprio instalador. Responda **Sim** à pergunta e aceite o pedido de administrador do Windows, uma vez por versão. Antes de registrar, ele faz backup dos bancos do Advance Steel.
- Se o Windows mostrar "O Windows protegeu o computador" (o `.exe` não tem assinatura digital), clique em **Mais informações → Executar assim mesmo**.
- Se recusar o pedido de administrador, o plugin funciona, mas as duas ligações não: rode o instalador de novo.

> [!TIP]
> **0.16.0:** o **Conector IA** agora também **modela**: o Claude Code pode criar vigas, pilares, chapas, parafusos, chumbadores e soldas, alterar propriedades, mover, copiar, apagar, numerar, ler a seleção, tirar imagem da vista e rodar C# na API do Advance Steel (26 ferramentas novas, `pasb_*`). Cada alteração é um passo de desfazer. O instalador `.exe` oferece registrar o conector no Claude Code. Ver [docs/AI-CONNECTOR.md](docs/AI-CONNECTOR.md).
>
> **0.15.4:** a janela **Classe IFC** abre mostrando a classe, o tipo e a descrição **atuais** das peças selecionadas (**VAR** quando elas diferem; deixar VAR mantém o valor de cada peça). Nova **lista das peças alteradas**: veja quais peças têm classe IFC escolhida, selecione ou dê zoom nelas e volte as escolhidas ao padrão ([docs/CLASSE-IFC.md](docs/CLASSE-IFC.md)).
>
> **0.15.3:** no **Contraventamento em X**, a chapa de base já sai **chanfrada** (50 mm no canto oposto ao clique, como o SteelX) e o gusset com 10 mm na ponta. O tamanho da chapa de base passa a ser **automático** (cobre o gusset e acompanha o ângulo da diagonal; o manual continua disponível), e os chanfros nunca chegam no furo do parafuso. A janela da ligação indica quais campos valem em cada modo.
>
> **0.15.2:** o **ESC** volta a encerrar o comando **Criar uma junta em um grupo de juntas** com as ligações do PASB (Contraventamento em X, Mão francesa e Sistema antidobra). Antes, cancelar o clique fazia o Advance Steel pedir o clique de novo, sem fim.
>
> **0.15.1:** no **Contraventamento em X**, o parafuso fica no centro do gusset e a chapa de base é centrada nele (aba Parafuso: "Posição do parafuso"; o modo antigo, c1 a partir da ponta do gusset, continua disponível). Novos campos c2 e c3 deslocam o parafuso ao longo da diagonal e na largura do gusset. O comando **Criar uma junta em um grupo de juntas** não trava mais com as ligações do PASB (antes ficava repetindo sem parar e o ESC não funcionava).
>
> **0.15.0:** botão **Classe IFC** (PASB > IFC): escolha a classe IFC das peças selecionadas, por exemplo perfis de uma laje → `IfcSlab` (FLOOR), vigas de laje → `IfcBeam` (JOIST) ou terças → `IfcMember` (PURLIN), com uma descrição opcional ("Laje 1"). A escolha fica gravada na peça e vale na exportação IFC ([docs/CLASSE-IFC.md](docs/CLASSE-IFC.md)). Nova ligação nativa **Mão francesa**, entre terça e banzo inferior ([docs/MAO-FRANCESA.md](docs/MAO-FRANCESA.md)).
>
> **0.14.3:** a **Importação de IFC** não para mais por causa de uma peça. Antes, um recorte que o motor geométrico não conseguia montar (ex.: paredes do Revit com o arco do contorno do recorte errado) cancelava o arquivo inteiro com "Processing halted due to model error". Agora esse arco é trocado por reta e a peça entra com o recorte; se ainda assim não houver solução, a peça entra sem o recorte. Os dois casos aparecem como aviso, e o log da xBIM fica em `%LOCALAPPDATA%\PASB\ifc-import.log`.
>
> **0.14.2:** os instaladores (o `.exe` e o `Instalar-PASB.cmd`) passam a registrar as ligações nativas do **Contraventamento em X** e do **Sistema antidobra** (o Windows pede administrador uma vez). Antes, só o `Registrar-Macros-PASB.cmd` fazia isso; sem ele, o contraventamento caía em silêncio na versão simples antiga e o antidobra não funcionava. Agora o botão avisa quando as ligações faltam ou são de outra versão.
>
> **0.14.1:** chapas e outras peças com furos não aparecem mais "transparentes" no visualizador. As faces com furos são trianguladas no próprio IFC, e as regiões que o Advance Steel junta numa face só (ex.: várias cabeças de parafuso no mesmo plano) são separadas.
>
> **Novidades da 0.14.0**
> - **Exportar IFC com o corpo real das peças:** cortes, recortes, furos, perfis do usuário (ex.: `Usr PERFIL U ENRIJECIDO`) e parafusos com cabeça, arruelas e porca. Antes, esses perfis saíam sem corpo e os parafusos eram só cilindros.
> - **Exportação resumida (padrão):** só tipo de aço, perfil, comprimento, peso por metro, peso total, área de pintura e marca (equivalentes para chapas, parafusos e soldas). Nos dados de um modelo de 35 mil objetos, as propriedades caíram de 3,57 milhões para 135 mil. A opção **Completas** continua na janela.
> - **Importar IFC corrigido:** a importação não abortava mais por causa de uma peça com eixos levemente tortos (`eCannotScaleNonUniformly`). Agora o desenho aparece, com zoom na estrutura.
>
> Passo a passo de exportação e importação: [INSTALACAO.md, seção 4](INSTALACAO.md#4-tutorial-exportar-e-importar-ifc). Detalhes técnicos: [docs/IFC-BODY.md](docs/IFC-BODY.md) e [docs/IFC-IMPORT.md](docs/IFC-IMPORT.md).

## ✨ Visão geral

Exportar um modelo de estrutura metálica para IFC costuma significar escolher entre duas perdas: **dados** (propriedades que somem no caminho) ou **posição** (o modelo chega na origem e precisa ser reposicionado à mão). Este projeto existe para eliminar as duas.

| | Recurso | O que significa |
|:-:|---|---|
| 🔌 | **Integração MCP** | Lê o modelo do Advance Steel através do AdvancedSteelMCP, sem modificar o repositório original |
| 🧩 | **Modelo neutro** | Camada intermediária independente do CAD, do protocolo e da biblioteca IFC — testável sem abrir o Advance Steel |
| 🗂️ | **Preservação integral** | Todas as propriedades acessíveis — gerais, herdadas, específicas e User Attributes — sem whitelist fechada |
| 🌎 | **Georreferenciamento real** | `IfcProjectedCRS` + `IfcMapConversion` a partir de um ponto de controle e do ângulo com o Norte |
| 🤖 | **Conector IA** | Um assistente de IA (Claude Code) lê o modelo e exporta IFC pelo próprio plugin, só por leitura — [docs/AI-CONNECTOR.md](docs/AI-CONNECTOR.md) |
| 👁️ | **Identidade Coordix** | Janelas e ícones da aba com a identidade visual Coordix · BIMOFFICE (paleta cobre/ink, IBM Plex quando instalada, símbolo do olho) |
| 🧩 | **Macros** | Contraventamento em X com barra redonda e esticador, tudo editável e regerável ([docs/BRACING.md](docs/BRACING.md)) |
| 🔢 | **Numeração itemizada** | Peças iguais recebem a mesma marca (vigas por perfil, chapas por espessura, parafusos por Ø × comprimento), com prévia e filtros ([docs/NUMBERING.md](docs/NUMBERING.md)) |
| 📥 | **Importação de IFC** | Qualquer IFC como sólidos ou malhas, separado por nível com cor por nível ([docs/IFC-IMPORT.md](docs/IFC-IMPORT.md)) |
| 🔗 | **IFC vinculado** | Vários IFCs como referência 3D em 0,0,0, com aviso quando um deles muda, atualização com um clique e escolha dos níveis e tipos que aparecem ([docs/IFC-LINK.md](docs/IFC-LINK.md)) |
| 📦 | **Exportador IFC4 próprio** | Não depende do exportador nativo; cada exportação gera um relatório de cobertura e limitações |

## 🧭 Arquitetura

```mermaid
flowchart TD
    AS["🏗️ Advance Steel 2027"] --> PL["Plugin / Adapter"]
    PL --> MCP["AdvancedSteelMCP<br/><sub>servidor existente</sub>"]
    MCP --> CL["MCP Client / Adapter"]
    CL --> NM["🧩 Modelo Neutro"]
    NM --> GEO["🌎 Georreferenciamento<br/><sub>SIRGAS 2000 / UTM</sub>"]
    NM --> IFC["📦 Exportador IFC4"]
    GEO --> IFC
    IFC --> OUT[("Arquivo .ifc<br/>+ relatório de validação")]

    classDef core fill:#1565C0,stroke:#0D47A1,color:#fff;
    classDef out fill:#2E7D32,stroke:#1B5E20,color:#fff;
    class NM,GEO,IFC core;
    class OUT out;
```

**Princípio central:** a API do Advance Steel não contamina o núcleo. O exportador consome **apenas** o modelo neutro, nunca o JSON bruto do MCP. Detalhes em [ARCHITECTURE.md](ARCHITECTURE.md).

### Mapeamento IFC4 previsto

| Advance Steel | IFC4 |
|---|---|
| Vigas / perfis | `IfcBeam` |
| Chapas | `IfcPlate` |
| Parafusos e chumbadores | `IfcMechanicalFastener` |
| Soldas | `IfcFastener` (WELD); o IFC4 não tem `IfcWeld` |
| Peças especiais | tipo específico ou `IfcBuildingElementProxy` |

Propriedades sem equivalente IFC padrão vão para **Property Sets customizados**, preservando nome técnico, valor, tipo, unidade e proveniência. Veja [IFC4-MAPPING.md](docs/IFC4-MAPPING.md).

## 🗺️ Roadmap

| Etapa | Descrição | Status |
|:-:|---|:-:|
| 1 | Fundação do projeto e especificações | ✅ Concluída |
| 2 | Integração com Advance Steel + inventário | 🟢 Diagnóstico próprio validado em vigas, ligações, chapas, parafusos e soldas; outras categorias pendentes |
| 3 | Modelo neutro e preservação integral | 🟢 v1 implementada (propriedades + geometria analítica) |
| 4 | Georreferenciamento (SIRGAS 2000 / UTM ou X,Y,Z + rotação) | 🟢 v1 implementada e testada; validação em visualizador pendente |
| 5 | Exportador IFC4 | 🟡 Corpo real das peças e exportação resumida na 0.14.0; validação em visualizador pendente |
| 6 | Interface, robustez e distribuição | 🟡 Instalador e guia prontos; validação em ambiente limpo pendente |

Lista completa de tarefas e critérios de saída em [docs/ROADMAP.md](docs/ROADMAP.md).

> [!NOTE]
> O projeto já tem código executável (diagnóstico, modelo neutro, georreferenciamento e exportador IFC4 v1). Nada é dado como "pronto" antes de ser validado em modelo real do Advance Steel 2027 e em visualizador IFC independente. Registro dos testes: [docs/DIAGNOSTIC-TEST-LOG.md](docs/DIAGNOSTIC-TEST-LOG.md).

## 📚 Documentação

| Documento | Conteúdo |
|---|---|
| [docs/BRACING.md](docs/BRACING.md) | Macro de contraventamento em X: montagem, parâmetros, edição |
| [docs/NUMBERING.md](docs/NUMBERING.md) | Numeração itemizada: regras, campos, filtros, segurança |
| [docs/IFC-IMPORT.md](docs/IFC-IMPORT.md) | Importação de IFC: níveis, cores, layers, blocos, xBIM |
| [docs/IFC-LINK.md](docs/IFC-LINK.md) | IFC vinculado: vários arquivos, posição 0,0,0, aviso de mudança e atualização |
| [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) | Licenças de terceiros (xBIM, OpenCascade) |
| [INSTALACAO.md](INSTALACAO.md) | Como instalar o plugin em qualquer computador (pacote pronto) |
| [docs/EXPORT-PERFORMANCE.md](docs/EXPORT-PERFORMANCE.md) | Desempenho da exportação IFC: perfis de leitura e medição de tempo |
| [docs/IFC-BODY.md](docs/IFC-BODY.md) | Corpo real das peças no IFC (cortes, furos, perfis do usuário, parafusos completos) e exportação resumida |
| [ARCHITECTURE.md](ARCHITECTURE.md) | Módulos, fluxo de dados e responsabilidades |
| [MCP-INTEGRATION.md](MCP-INTEGRATION.md) | Diretrizes de integração com o AdvancedSteelMCP |
| [MCP-REVIEW.md](MCP-REVIEW.md) | Auditoria do código-fonte do MCP |
| [LOCAL-VALIDATION.md](LOCAL-VALIDATION.md) | Roteiro de testes somente leitura no Advance Steel |
| [docs/NEUTRAL-MODEL.md](docs/NEUTRAL-MODEL.md) | Contrato do modelo neutro |
| [docs/PROPERTY-PRESERVATION.md](docs/PROPERTY-PRESERVATION.md) | Política de preservação integral de propriedades |
| [docs/IFC4-MAPPING.md](docs/IFC4-MAPPING.md) | Matriz de mapeamento para IFC4 |
| [IFC-EXPORTER.md](IFC-EXPORTER.md) | Especificação do exportador IFC |
| [GEOREFERENCING.md](GEOREFERENCING.md) | Especificação do georreferenciamento |
| [docs/AI-CONNECTOR.md](docs/AI-CONNECTOR.md) | Conector IA: ponte local, servidor MCP próprio, ferramentas e instalação |
| [decisions/](decisions/) | Registros de decisões de arquitetura (ADRs) |

## 🙏 Créditos

- [AdvancedSteelMCP](https://github.com/Shame625/AdvancedSteelMCP), usado como infraestrutura externa.
- Autodesk Advance Steel é marca registrada da Autodesk, Inc. Este é um projeto independente, sem afiliação com a Autodesk.

<div align="center">

---

Feito com ☕ e aço por **Brunno**

</div>
