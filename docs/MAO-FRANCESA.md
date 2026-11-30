# Ligação nativa: mão francesa (terça x banzo inferior)

Ligação **"PASB - Mão francesa"** (`PasbMaoFrancesa`, `Pasb.Joints.KneeBraceJoint`). Geometria em `src/Pasb.Connector/KneeBrace.cs`, com teste em `tests/Pasb.Connector.Tests`.

## Como usar

PASB > **Mão francesa** (ou Menu de ligações). Clique a **terça** e depois o **banzo inferior** da tesoura. A ligação cria, de um ou dos dois lados da tesoura:

- **Mão francesa:** cantoneira (ou outro perfil) **na lateral da terça**. A aba encosta na face externa da alma, nunca por baixo da terça. A outra aba sai para fora.
- **Chapa no banzo:** fica no mesmo plano da alma, encostada na face lateral do banzo e soldada nela.
- **Parafusos na terça:** atravessam a aba da mão francesa e a alma da terça.
- **Parafusos na chapa:** atravessam a aba da mão francesa e a chapa.

Para editar: botão direito numa peça da ligação (cantoneira, chapa, parafuso ou solda) > Editar ligação. A última configuração usada fica em `%APPDATA%\PASB\mao-francesa-settings.json` e vira o padrão da próxima ligação. Registro do recálculo: `%LOCALAPPDATA%\PASB\mao-francesa.log`.

## Abas

| Aba | Campos |
|---|---|
| 1 - Geral | Lados (os dois, só + ou só −, no sentido da terça); distância do eixo da tesoura ao parafuso na terça; altura do parafuso na alma (0 = meio) |
| 2 - Mão francesa | Perfil e material; quina ao furo (0 = 55% da aba); quina embaixo ou em cima da linha de furos; distância do furo a cada ponta |
| 3 - Chapa no banzo | Espessura, material, comprimento, altura acima do banzo, quanto desce abaixo do topo (0 = até a base), folga até o banzo, chanfro, posição do furo (da face do banzo e acima do topo), solda (espessura, oficina ou montagem) |
| 4 - Parafusos na terça | Norma, classe, diâmetro, conjunto, quantidade, espaçamento, folga do furo |
| 5 - Parafusos na chapa | Os mesmos campos, para a ligação na chapa |

Padrões: L40X4 em ASTMA36, parafuso na terça a 600 mm do eixo da tesoura, chapa 6,35 × 150 × 120 com chanfro de 40, parafuso M12 10.9 (14399-4, Mu2S), como nos encostos de terça do projeto ESAP.

## Geometria

Sistema de cada lado: U ao longo da terça, saindo da tesoura; V na altura da alma, para cima (V = 0 na face de baixo da terça); W normal à alma, para fora (W = 0 na face externa da alma). A linha de furos vai do parafuso da chapa até o da terça. Os parafusos extras descem (terça) ou sobem (chapa) pela mão francesa. As pontas ficam à distância pedida do último furo. A chapa tem a espessura para dentro (−W), para a aba da cantoneira encostar nela e na alma no mesmo plano.

Avisos no log: inclinação fora de 25° a 70°, furo perto da borda da chapa, parafusos ocupando mais de 60% da alma. É erro, e a ligação não é criada, quando a mão francesa não sobe da chapa para a terça ou quando o furo fica fora da chapa.
