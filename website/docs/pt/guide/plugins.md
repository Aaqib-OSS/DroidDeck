# Plugins do Stream Deck (experimental)

O DroidDeck consegue rodar alguns plugins do Stream Deck a partir de um arquivo `.streamDeckPlugin`
que você já tem, e usar as ações deles no deck. O recurso é **experimental** e vem **desligado**.

!!! warning "Um plugin é um programa rodando no seu PC"
    Um plugin é código de terceiros. Ele roda com todas as permissões do seu usuário do Windows: pode
    ler, mudar e apagar seus arquivos e usar a internet. O DroidDeck não revisa nem isola o que ele
    faz. Instale só plugins de quem você confia.

- **Não há promessa de compatibilidade.** Um plugin pode não funcionar, ou parar de funcionar depois
  de uma atualização do DroidDeck ou do próprio plugin.
- **Itens do Elgato Marketplace não têm suporte**, mesmo os grátis. Os
  [termos de uso da Elgato](https://www.elgato.com/us/en/s/terms-of-use) restringem o uso do conteúdo
  do serviço dela em outros aplicativos. Use plugins distribuídos fora do Marketplace, por exemplo no
  GitHub, e siga a licença de cada um.
- **Plugins protegidos (criptografados)** não abrem, e o DroidDeck não tenta abri-los.
- O DroidDeck não baixa plugins.

Elgato e Stream Deck são marcas dos seus respectivos donos, citadas aqui só para dizer com que
formato de arquivo o DroidDeck trabalha. O DroidDeck é um projeto independente: não é afiliado,
patrocinado nem aprovado pela Elgato ou pela Corsair.

## Ligar e instalar um plugin

Tudo aqui é feito no [configurador do PC](../getting-started/configurator.md)
(`http://localhost:4787`). Celulares e outros computadores não ligam o recurso nem gerenciam plugins.

1. Na barra lateral, abra **Integrações** e, no fim da lista, **Avançado → Plugins (experimental)**.
2. Ligue **Ativar plugins (experimental)**, leia o aviso e confirme.
3. Clique em **Instalar de um arquivo** e escolha o `.streamDeckPlugin` (até 100 MB).

Plugins feitos em Node.js precisam do **Node.js instalado no PC** (versão 20 ou mais nova, ou mais
nova se o plugin pedir), de [nodejs.org](https://nodejs.org). O DroidDeck não baixa. A tela diz se ele
foi encontrado e quais plugins precisam dele. Depois de instalar o Node.js, reinicie o plugin.

Cada plugin na tela tem:

- uma chave para desativar sem desinstalar;
- o status: **Rodando**, **Iniciando**, **Parado** (nenhum botão salvo usa o plugin, ou ele está
  esperando para reiniciar), **Falhou** (desistiu depois de cair várias vezes), **Não suportado** ou
  **Desativado**;
- **Reiniciar**, que também zera a contagem de falhas;
- **Logs**, com o que o DroidDeck e o plugin escreveram. Os logs podem ter dados das suas contas:
  confira antes de compartilhar;
- **Desinstalar**, que **apaga as configurações do plugin**, inclusive logins em contas. Os botões dele
  continuam nos perfis, mas param de funcionar.

Instalar um arquivo mais novo do mesmo plugin atualiza e mantém as configurações.

## Usar num botão

No editor de botões do PC, escolha a ação **Plugin (experimental)**, depois o plugin e uma das ações
dele. Ações de plugin valem no toque, no toque longo, no toque duplo, como ação do estado ligado de um
botão de dois estados e como [passo de multi-ação](#multi-actions).

- Com o **Rótulo** vazio, o botão mostra o título que o plugin mandar. O seu rótulo sempre vale mais.
- A imagem do plugin ocupa a tecla inteira. Se você der ao botão um ícone ou imagem próprios, o seu
  aparece no lugar.
- Uma tecla que não está funcionando diz isso: **Iniciando**, **Parado**, **Falhou**,
  **Indisponível** (não instalado, desativado, ou uma ação que não roda aqui) ou **Plugins
  desligados**.
- Um sinal de certo ou de atenção pisca na tecla quando o plugin pede.

No celular você aperta, move e copia botões de plugin, e muda o rótulo, o ícone e as cores. Criar um,
ou trocar o plugin ou a ação que ele roda, só no PC.

## Segurar a tecla { #hold }

Um botão de plugin funciona como uma tecla: o plugin recebe o aperto quando o dedo **encosta** e o
soltar quando o dedo **sai**, então comportamentos de "segurar" (falar enquanto segura, repetir
enquanto apertado) funcionam. Vale no celular e no [deck no navegador](../getting-started/browser-usb.md).
No configurador do PC, onde um clique no botão só o seleciona, escolha a ação, salve e use
**Segure para testar**.

A regra:

- **O botão é segurado de verdade** quando tudo o que o toque roda é de plugin **e** ele não tem toque
  longo nem toque duplo. Num botão de dois estados, a ação do estado ligado, se houver, também precisa
  ser de plugin.
- **Nos outros casos o plugin recebe um toque**, apertar e soltar em seguida: com toque longo ou toque
  duplo no botão (para distinguir os gestos, o toque só pode ser enviado depois), nas ações do toque
  longo e do toque duplo, em [multi-ações](#multi-actions), em [automações](automations.md) e ao ativar
  o botão por um leitor de tela.
- Num botão segurado, o toque longo não mostra o aviso de como editar (como nas teclas em modo
  segurar). Para editar, use o lápis.
- Arrastar para trocar de perfil começando em cima do botão não o aperta: o aperto sai depois de uns
  80 ms com o dedo parado (um toque mais curto é enviado ao soltar).

O PC solta a tecla sozinho quando não dá para ter certeza de que alguém ainda a segura:

- a conexão do aparelho cai, ou o app vai para o fundo, o navegador perde o foco ou o botão sai da
  tela (outro perfil);
- o aparelho passa **10 segundos** sem dar sinal (app travado, rede que sumiu);
- o aperto passa de **10 minutos**;
- o botão é apagado, movido ou passa a usar outra ação, ou o plugin é reiniciado, desativado,
  atualizado ou desinstalado, ou o DroidDeck fecha. Se o plugin cair, o aperto simplesmente acaba.

Dois aparelhos no mesmo botão fazem **um aperto só**, como numa tecla: o plugin recebe um aperto, um
botão de dois estados alterna uma vez, e a tecla sobe quando o último soltar. Um toque que chega
enquanto ela está apertada é ignorado.

Segurar precisa do app e do PC atualizados. Um app antigo continua enviando um toque, e um app novo
ligado a um PC antigo também.

## Em multi-ações { #multi-actions }

No configurador do PC, o editor de [multi-ação](multi-action.md) tem o tipo de passo **Plugin
(experimental)**, com o plugin e a ação. Só aparecem as ações que o plugin permite em multi-ações
(`SupportedInMultiActions` no manifest).

- Cada passo é uma instância própria do plugin, com configurações próprias, mesmo com dois passos
  iguais. A tela de configuração abre no próprio passo, depois de salvar o botão.
- Numa ação com mais de um estado, escolha o **Estado desejado**. O DroidDeck o envia ao plugin
  (`userDesiredState`); **quem decide o que fazer com ele é o plugin**. Num passo, o DroidDeck não
  alterna o estado sozinho.
- O passo envia apertar e soltar em seguida. A multi-ação espera o plugin receber o toque antes de
  seguir (por até 11 segundos, se o plugin estiver subindo); ela não sabe quando o plugin terminou o
  que ia fazer. Use a espera do passo seguinte se a ordem importar.
- Um passo não tem tecla no deck: o título e a imagem que o plugin mandar para ele não aparecem. O
  sinal de certo ou de atenção pisca no botão da multi-ação.

## Telas de configuração das ações (Property Inspector) { #settings-screens }

Algumas ações trazem uma tela de configuração própria, uma página web feita pelo autor do plugin. No
configurador do PC, escolha a ação, **salve o botão** e clique em **Configurar ação**, abaixo da lista
de ações. O que você muda nessa tela é salvo na hora; não é preciso salvar o botão de novo.

A tela só abre no configurador aberto no PC como `http://localhost:4787` ou `http://127.0.0.1:4787`.
Celulares e outros computadores não a abrem. Ela fecha sozinha se o plugin reiniciar, parar, for
desativado, atualizado ou desinstalado, se o recurso for desligado, ou se o botão for removido ou
trocar de plugin ou de ação.

### Como ela fica isolada

A tela é código de terceiros rodando no seu navegador, então o DroidDeck a mantém separada do
configurador: ela vem de um servidor à parte, que só o próprio PC alcança, e roda num sandbox sem
acesso ao configurador, ao armazenamento dele nem à chave de acesso. Ela só lê e muda as
configurações daquele botão e as configurações compartilhadas do próprio plugin, conversa com o
plugin dela e pede para abrir um endereço da web no PC. Isso protege o DroidDeck da *tela*. Não torna
o *plugin* seguro: o plugin continua sendo um programa com acesso total à sua conta de usuário.

### Limites { #settings-screen-limits }

As telas são feitas para o aplicativo do Stream Deck, e algumas não funcionam aqui, no todo ou em
parte:

- **Nada fica guardado no navegador.** `localStorage` e `sessionStorage` funcionam só **enquanto a
  tela está aberta**: ao fechar, o que a tela escreveu ali se perde (o que ela salvar como
  configuração do botão ou do plugin continua salvo). Cookies são ignorados. IndexedDB dá erro, o que
  pode parar a tela.
- **Rede quase nenhuma.** A tela só conversa com o DroidDeck e lê os próprios arquivos (da lista
  abaixo), inclusive com `fetch` ou `XMLHttpRequest`. Nada de serviços da web: ela precisa pedir os
  dados ao plugin dela.
- **Só arquivos locais**: scripts, estilos, imagens e fontes precisam estar dentro do plugin. Nada é
  carregado de CDN (a única exceção é a `sdpi-components`, abaixo). `eval` e `new Function` são
  bloqueados.
- Só estes tipos de arquivo são entregues: HTML, CSS, JS (`.js`, `.mjs`), PNG, JPEG, GIF, WEBP, SVG,
  ICO e fontes (WOFF, WOFF2, TTF, OTF), e nada que esteja numa pasta `logs`.
- **Arquivos `.json` não são entregues**, porque um plugin pode guardar tokens ou cache neles. A
  exceção são os textos traduzidos: `en.json`, `de.json`, `es.json`, `fr.json`, `ja.json`,
  `ko.json`, `zh_CN.json` e `zh_TW.json` na raiz do plugin, e deles só os textos da seção
  `Localization`.
- **Sem popups.** Um link para a web, ou uma página que chama `window.open`, abre o endereço **no
  navegador do PC** (só `http` e `https`, com o mesmo limite de frequência dos plugins: um
  endereço recusado só aparece nos logs do plugin). A tela não recebe a janela aberta, então um login
  que depende de conversar com ela, ou que abre uma janela vazia antes, não funciona: o plugin precisa
  receber o resultado por conta própria. `alert`, `confirm`, downloads e envio de formulário também
  não funcionam.
- Escolher arquivo ou pasta não dá ao plugin o caminho real do que você escolheu.
- Se a tela tentar ir para outra página (sem ser por um link para a web), o DroidDeck a fecha. Isso
  não impede que o pedido em si seja feito, e esse pedido pode levar no endereço o que a tela
  enxerga, inclusive as configurações do botão e as compartilhadas do plugin.
- A tela aparece sobre um fundo escuro, como no aplicativo do Stream Deck.
- Muitas telas buscam a biblioteca `sdpi-components`, feita para elas, no site
  `sdpi-components.dev`. O DroidDeck traz uma cópia (versão 4.0.1, licença MIT): quando um
  `<script>` da tela de configuração aponta para o endereço `releases/v3` ou `releases/v4` dela,
  entra essa cópia, sem acesso à internet. A versão pode não ser a que o plugin esperava. Outros
  endereços, outras versões e bibliotecas carregadas por JavaScript continuam bloqueados.
- A biblioteca `sdpi-components` (4.0.1) foi testada com a página de
  exemplo dela: texto, senha, marcação, escolha, controle deslizante, data, cor, listas vindas do
  plugin e campos preenchidos por ele são salvos e voltam ao reabrir. O campo de arquivo guarda só o
  nome do arquivo (veja acima). Nem todos os componentes e opções da biblioteca foram testados.

## Dials (Stream Deck +) { #dials }

Ações feitas para os dials do Stream Deck + (`Controllers: ["Encoder"]` no manifest) podem ser
colocadas no deck como um botão **dial**: em cima, a tela do dial (a fatia de 200 × 100 da tela de
toque); junto dela, os controles. Um celular não tem botões de girar, então os gestos são estes:

| No Stream Deck + | No DroidDeck |
|---|---|
| Girar o dial | Arrastar **na vertical** sobre a tela do dial (para cima = sentido horário), ou os botões **−** e **+** (segurando, repetem) |
| Apertar e soltar o dial | O botão do meio: o plugin recebe o aperto quando o dedo encosta e o soltar quando sai |
| Girar apertado | Segurar o botão do meio com um dedo e girar com outro (arrastando na tela ou nos botões −/+) |
| Tocar na tela | Tocar na tela do dial (o plugin recebe a posição) |
| Toque longo na tela | Segurar o dedo parado na tela do dial |

- Arrastar **na horizontal** continua trocando de perfil, mesmo começando em cima do dial.
- No [deck no navegador](../getting-started/browser-usb.md): clique no dial (ou chegue nele com Tab)
  e use as **setas** para girar, **PageUp/PageDown** para girar 5 passos, **Enter** ou **espaço** para
  apertar (segurando a tecla, o dial fica apertado), **T** para tocar na tela (**Shift+T** = toque
  longo). A **roda do mouse** também gira.
- Com leitor de tela, a tela e cada controle são lidos separados, com o que o plugin diz que cada
  gesto faz. Dá para fazer tudo sem arrastar. Ativar o botão do meio vale como um toque curto.

### Colocar um dial no deck

No editor de botões **do PC**, escolha a ação **Plugin (experimental)**, o plugin e a ação. Uma ação
só de dial vira dial sozinha; se ela serve de tecla e de dial, escolha **Tecla** ou **Dial**. O botão
novo cresce para **2 × 2** casas, o tamanho recomendado; **2 × 1** também fica bom (os controles vão
para o lado). Em **1 × 1** funciona, mas os controles ficam pequenos. Depois de salvar, **Teste o dial
salvo**, no próprio editor, funciona como no celular.

- Dial só vale na ação do **toque**. Toque longo, toque duplo, dois estados e informação no botão não
  se aplicam a um dial, e uma [multi-ação](#multi-actions) não tem passos de dial.
- O plugin recebe a linha **0** e, como coluna, a coluna do botão no perfil. Dois dials podem ter a
  mesma coluna; o plugin os distingue pelo contexto. O DroidDeck continua se apresentando como um
  aparelho de teclas, não como um Stream Deck +.
- Um [toque comum](#hold) num dial (uma automação ou um app antigo) vira apertar e soltar.
- O botão do meio segue as regras de [segurar a tecla](#hold): o PC solta o dial sozinho se a conexão
  cair, sem sinal por 10 s, depois de 10 minutos, ou se o botão mudar ou o plugin reiniciar.

### A tela do dial

O DroidDeck desenha os layouts embutidos (`$X1`, `$A0`, `$A1`, `$B1`, `$B2`, `$C1`) e layouts
próprios em `.json` da pasta do plugin, e atende `setFeedback`, `setFeedbackLayout`,
`setTriggerDescription`, `setTitle` e `setImage` (a imagem vai para o item `icon`). O seu **rótulo**
fica no lugar do título do plugin, e o seu ícone ou imagem no lugar do item `icon`. O desenho é
próprio do DroidDeck: fontes, proporções das barras e os cinco tipos de barra são **parecidos**, não
idênticos, e não foram comparados com um Stream Deck + de verdade.

#### Limites { #dial-limits }

Tudo o que vem do plugin é conferido no PC:

- **Layout:** de 1 a 24 itens, dentro de 200 × 100, sem sobreposição no mesmo `zOrder`, com chaves
  únicas (letras, números, `-` e `_`); arquivo de até 32 KB, dentro da pasta do plugin. Um layout que
  quebra uma regra é recusado inteiro (o motivo vai para os logs) e vale o anterior. Um layout
  inválido no manifest vira `$X1`, que também é o padrão.
- **Cores:** `#rgb`, `#rrggbb`, um nome de cor ou `transparent`; degradês com até 8 paradas. Textos de
  até 256 caracteres. Uma propriedade inválida é ignorada sozinha.
- **Imagens:** as mesmas regras das teclas (SVG sem script nem referências externas; nada é buscado
  na rede), com até 400 px de lado. Há um limite para a soma das imagens de um dial.
- No título, a cor, a fonte e o alinhamento que o `setFeedback` mandar são ignorados, como no Stream
  Deck (onde essa escolha é do usuário).
- **Ritmo:** os giros são somados no celular e no PC (no máximo um `dialRotate` a cada 30 ms, e um
  giro ou toque que não pode ser entregue em 2 s é descartado, não repetido depois). A tela é enviada
  aos aparelhos no máximo umas 5 vezes por segundo, então animações perdem quadros, e a resposta ao
  girar pode levar uns décimos de segundo.

Precisa do app e do PC atualizados. Num **app antigo**, um dial aparece como uma tecla com o ícone e o
título, e tocar nele aperta e solta. Um app novo ligado a um **PC antigo** mostra uma tecla comum.

## Avisos do sistema { #system-events }

- **Aplicativos** (`ApplicationsToMonitor` do manifest): o plugin é avisado quando um dos
  executáveis que **ele declarou** abre ou fecha (`applicationDidLaunch` /
  `applicationDidTerminate`), com o nome como o manifest o escreve, sem diferenciar maiúsculas. Os
  que já estavam abertos quando o plugin subiu são avisados logo no começo. O DroidDeck só olha a
  lista de processos (a cada 2 s) enquanto um plugin que declarou aplicativos está rodando, e não
  manda a ele o nome de nenhum outro processo. Até 32 aplicativos por plugin. Um programa que abre e
  fecha entre duas olhadas pode passar despercebido.
- **PC acordando**: ao voltar da suspensão ou da hibernação, os plugins rodando recebem
  `systemDidWakeUp`. O DroidDeck não manda os `willAppear` de novo: as teclas continuaram lá.
- **Grade do deck**: o deck do DroidDeck é um aparelho virtual só. Quando o número de linhas ou
  colunas muda, o plugin recebe `deviceDidChange`. Como o aparelho existe enquanto o DroidDeck está
  aberto (com ou sem celular conectado), não há `deviceDidDisconnect`.

## Recursos de uma ação { #resources }

`getResources`, `setResources` e `didReceiveResources` funcionam, no plugin e na tela de
configuração. Os recursos são guardados no PC com as configurações do botão (cifrados, copiados com
o botão, fora de backups e links).

- No Stream Deck, os arquivos apontados vão junto quando a ação é exportada. **No DroidDeck não**:
  ele só guarda os textos (os caminhos) e nunca abre, copia ou entrega o que eles apontam.
- Limites: 32 itens, chave de até 128 caracteres, valor de até 1024, 16 KB no total. Acima disso, ou
  com um valor que não é texto, o pedido é ignorado e o que estava guardado continua.

## Perfis que vêm com o plugin { #bundled-profiles }

Um plugin pode trazer perfis prontos (`Profiles` no manifest) e pedir para o deck abrir um deles
(`switchToProfile`).

- **O plugin não instala nada sozinho.** Os perfis aparecem no cartão dele, na tela de plugins do
  configurador do PC, com o botão **Instalar perfil**. Se o plugin pedir um perfil que não está
  instalado, nada muda e o cartão avisa que ele pediu. O `AutoInstall` do manifest é ignorado.
- Instalar cria **perfis novos**; nenhum perfil seu é alterado. Do arquivo ficam os títulos, as
  imagens, **as ações do próprio plugin** (com as configurações delas) e a navegação entre as pastas
  do mesmo arquivo. Atalhos, abrir programa, multi-ações, ações do Stream Deck, do OBS ou de outro
  plugin ficam **sem ação**. Os arquivos dos [recursos](#resources) não são extraídos.
- O formato `.streamDeckProfile` não é documentado pela Elgato: o DroidDeck lê os mesmos formatos da
  [importação de perfis](import-share.md). Um arquivo pode não abrir. Botões fora da grade são
  reorganizados, como na importação, e os dials do arquivo são ignorados.
- O plugin **só troca para os perfis que o próprio manifest declara e que você instalou**. Ele não
  consegue abrir, listar nem ler os seus perfis, e não recebe resposta ao pedido. No máximo uma troca
  por segundo.
- A troca acontece nos celulares e no [deck no navegador](../getting-started/browser-usb.md) que
  estão abertos, não no configurador. Um pedido sem nome de perfil volta ao perfil que estava aberto,
  só se foi esse plugin que trocou e você não mudou de página desde então. O `page` escolhe a página
  (a partir de 0; sem ele, a primeira).
- Apagar o perfil instalado faz o botão **Instalar perfil** voltar. Desinstalar o plugin não apaga os
  perfis. Se você puser botões seus num perfil instalado, o plugin pode levar o deck até ele, mas não
  fica sabendo o que há nele nem aperta nada.

## O que não funciona

- **Algumas telas de configuração das ações.** Veja [os limites](#settings-screen-limits).
- **Rodar sem botão salvo.** Uma ação de plugin só roda a partir de um botão salvo (inclusive como
  passo da multi-ação dele, ou quando uma [automação](automations.md) o aperta).
- A barra do **Stream Deck Neo**, os plugins antigos em HTML e **deep links** (`didReceiveDeepLink`): o DroidDeck não
  registra o endereço `streamdeck://` no Windows. Um login de plugin que termina nesse endereço não
  volta para o DroidDeck.

Enquanto um plugin está rodando, todos os botões salvos dele contam como visíveis, em todos os perfis.
Um plugin pode pedir para abrir um endereço da web: ele abre **no navegador do PC** (só `http` e
`https`, com limite de frequência).

## Configurações e backups

As configurações dos plugins, que podem incluir tokens de contas, ficam só no PC, cifradas. Elas não
vão para os celulares, e [backups e links de compartilhamento](import-share.md) não as incluem: levam
só qual plugin e ação cada botão usa. Um perfil restaurado em outro PC começa com as configurações
vazias. Veja [arquivos e configurações](../reference/files.md) e a
[API de plugins](../reference/api.md#plugins).
