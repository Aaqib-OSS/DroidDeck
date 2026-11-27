# Aparência

O app do celular tem configurações de visual próprias, em **Configuração → Aparência**. As mudanças valem
na hora e ficam salvas no celular, então cada aparelho pode ter um visual diferente.

![Deck com o tema Neon](../../assets/screenshots/deck-neon.png)

## Temas

Um tema define o fundo, as cores e o estilo dos botões do app inteiro com um toque:

| Tema | Visual |
|---|---|
| **Clássico** | Cinza-escuro com azul, botões sólidos (o visual original). |
| **Neon** | Azul-marinho, moldura dupla com canto chanfrado. |
| **OLED** | Preto puro com botões em contorno. Economiza bateria em telas OLED. |
| **Âmbar** | Tons escuros quentes com âmbar, botões sólidos. |
| **Synthwave** | Roxo profundo com magenta, moldura dupla. |

![Tela Aparência: temas, cor de destaque e estilo dos botões](../../assets/screenshots/appearance-themes.png)

Por cima do tema, dá para trocar:

- **Modo** — *Sistema* segue o claro/escuro do celular; *Claro* e *Escuro* fixam um deles. Os temas
  acima descrevem o visual escuro; o claro é derivado da cor de destaque.
- **Cor de destaque** — a cor de interruptores, links e realces. *Do tema* mantém a do próprio tema.
- **Estilo dos botões** — *Sólido* (preenchido com a cor do botão), *Contorno* (borda na cor do botão)
  ou *Moldura* (moldura dupla com o canto colorido). *Do tema* mantém o do próprio tema.

Nos estilos *Contorno* e *Moldura*, a cor escolhida para o botão no configurador vira a cor do ícone e
do canto, em vez do preenchimento. Cores neutras, como o cinza padrão do editor, ficam brancas.

![Deck com o tema OLED e destaque âmbar](../../assets/screenshots/deck-oled.png)

## Arquivos de tema { #theme-files }

Além dos temas do app, dá para instalar os seus ou os de outras pessoas. Um tema é um arquivo
`.json` com cores e um estilo de botão. São só dados: nada nele é executado.

Em **Tema**:

- **Importar tema** instala o arquivo no PC e o aplica no aparelho em uso. Escolher arquivo funciona
  no navegador (no configurador do PC, por exemplo), não no app Android. Os temas instalados passam
  a aparecer ao lado dos temas do app em todos os aparelhos pareados com aquele PC. Importar um tema
  com o mesmo `id` de um instalado o substitui.
- **Exportar visual atual** salva o tema em uso, com a sua cor de destaque e o seu estilo de botão,
  como um novo arquivo de tema. No navegador ele é baixado; no celular, abre o compartilhamento do
  Android.
- O ícone de lixeira embaixo de um tema instalado o exclui do PC.

Cada aparelho guarda uma cópia do tema instalado que está usando, então o visual continua com o PC
desligado. Se o tema for excluído no PC, ou você trocar para um PC que não o tem, o aparelho continua
com a cópia, e a tela Aparência avisa, até você escolher outro tema. Quando o tema muda no PC, a
cópia é atualizada.

Como nos temas do app, as cores valem para o visual escuro; o claro usa só o destaque. Se o texto
ficar difícil de ler, a tela avisa, mas o tema pode ser usado mesmo assim. Os temas entram no
[backup](profiles.md#backup).

### Formato

```json
{
  "format": 1,
  "id": "rosa-noite",
  "name": "Rosa da noite",
  "colors": {
    "accent": "#FF4081",
    "background": "#12080F",
    "surface": "#1F0F1A",
    "tile": "#2A1523",
    "outline": "#F8D7E6",
    "active": "#00897B",
    "foreground": "#FFEEF5"
  },
  "tileStyle": "frame"
}
```

| Campo | Obrigatório | O que é |
|---|---|---|
| `format` | sim | Versão do formato: `1`. Um arquivo com número maior é recusado até o DroidDeck ser atualizado. |
| `id` | sim | Identifica o tema e dá nome ao arquivo no PC: de 1 a 64 caracteres entre `a-z`, `0-9`, `-` e `_`, começando por letra ou número. Os ids dos temas do app (`classico`, `neon`, `oled`, `ambar`, `synthwave`) e os nomes de dispositivo do Windows (`con`, `nul`, `com1`…) são reservados. |
| `name` | sim | Nome mostrado no app, de 1 a 40 caracteres. Não é traduzido. |
| `colors.accent` | sim | Interruptores, links e realces. |
| `colors.background` | sim | Fundo da tela. |
| `colors.surface` | sim | Cartões, janelas e painéis. |
| `colors.tile` | sim | Botões sem cor própria. |
| `colors.outline` | sim | Molduras e contornos; também tinge os degraus das superfícies. |
| `colors.active` | não | Cor de "ligado" dos botões sem cor de ativo própria. Padrão: vermelho escuro. |
| `colors.foreground` | não | Ícone e texto dos botões. Padrão: branco; no estilo *Sólido*, preto ou branco conforme o preenchimento. No *Sólido*, vale para os botões sem cor própria. |
| `tileStyle` | sim | `solid`, `outline` ou `frame`. |

As cores são escritas como `#RRGGBB`. O arquivo pode ter até 16 KB, campos desconhecidos são
ignorados, e o PC guarda até 100 temas. A cor do texto do app não faz parte do tema (no visual
escuro ela é clara), então use `background` e `surface` escuros.

## Idioma

**Idioma** escolhe o idioma do app: **Automático** (o do aparelho), **Português**, **English** ou **Español**. Os
tipos de ação e as mensagens que vêm do PC seguem o mesmo idioma.

## Seguir o app em foco

**Seguir o app em foco** deixa este celular trocar de perfil sozinho quando um programa com perfil
próprio ganha o foco no PC (veja [Perfis](profiles.md#auto-switch)). Vem ligado.

## Vibração

**Vibrar ao tocar** faz o celular vibrar ao encostar num botão, como um botão físico: *Desligada*,
*Leve*, *Média* ou *Forte*. Quando um timer termina, o celular vibra forte (a menos que a vibração
esteja desligada).

## Só o deck

**Só o deck** esconde a aba de áudio: o app abre direto no deck, em tela cheia e sem as abas de baixo.
Bom para um celular que fica na mesa só como deck.

![Prévia ao vivo e o interruptor Só o deck](../../assets/screenshots/appearance-top.png)

Para voltar às configurações, toque no botão de tela cheia no canto inferior direito: a barra de cima
volta com o botão **⚙️ Configurações**.

**Restaurar**, no canto superior direito da tela Aparência, volta ao tema padrão.
