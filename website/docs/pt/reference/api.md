# API

O servidor do DroidDeck expõe uma API REST e um hub SignalR na porta `4787`. O app do celular e o
configurador usam os dois, e você pode usá-los para criar seus próprios clientes ou automações.

## Autenticação

Todo endpoint exige a chave de API, exceto `GET /api/ping` e `GET /api/pairing/local-key`.
Envie a chave de uma destas formas:

- header `X-API-KEY: <key>`
- header `Authorization: Bearer <key>`
- query string `?access_token=<key>` (usada no WebSocket do SignalR)

`GET /api/pairing/local-key` só retorna `{key}` para requisições do próprio PC (loopback) e recusa
requisições cross-site do navegador. O endereço usado também precisa ser `localhost`, `127.0.0.1` ou
`[::1]`: com outro nome no cabeçalho `Host`, a resposta é `403` (proteção contra DNS rebinding). O CORS só permite origens em loopback e em faixas de rede privada.

Falhas de integração retornam `502` com `{error}`.

## Ações privilegiadas

**Atalho de teclado**, **abrir programa**, **ativar janela** e **script** executam código no PC, e a **requisição HTTP**
sai com o acesso de rede do PC, então ficam protegidas até de quem tem a chave. Requisições que não vêm do próprio PC (loopback) não podem:

- executá-las pelo `execute`; use o `press` com um botão salvo no PC;
- criar um botão com uma dessas ações, ou mudar os parâmetros dela, pelo `POST profiles`. Mover,
  renomear, mudar a cor e apagar esses botões continua liberado.

Uma multi-ação conta como privilegiada se qualquer passo dela for. [Ações de plugin](#plugin-buttons) (experimental) rodam código de
terceiros e seguem a mesma regra. Requisições recusadas retornam
`403` com `{error}`.

Conexões de um celular pelo [cabo USB](../getting-started/browser-usb.md#usb) chegam pelo loopback,
através do `adb`; o servidor as reconhece e as trata como remotas, não como o PC.

## Exemplos

```bash
# Is the server up?
curl http://192.168.0.10:4787/api/ping

# Toggle Discord mute
curl -X POST http://192.168.0.10:4787/api/StreamDeck/execute \
  -H "X-API-KEY: $KEY" -H "Content-Type: application/json" \
  -d '{"type":"discord","parameters":{"operation":"toggleMute"}}'

# Mute Spotify
curl -X POST http://192.168.0.10:4787/api/StreamDeck/execute \
  -H "X-API-KEY: $KEY" -H "Content-Type: application/json" \
  -d '{"type":"mixer","parameters":{"operation":"mute","processName":"Spotify"}}'
```

## Deck: `/api/StreamDeck` { #deck-apistreamdeck }

| Método | Rota | Descrição |
|---|---|---|
| GET | `profiles` | Lista os perfis. |
| GET | `profiles/{id}` | Retorna um perfil. |
| POST | `profiles` | Cria ou atualiza um perfil. Dispara `ReceiveDeckUpdate`. |
| DELETE | `profiles/{id}` | Apaga um perfil. Dispara `ReceiveDeckUpdate`. |
| POST | `press` | Aperta um botão salvo (`{profileId, buttonId, gesture}`; `gesture` é `tap` (padrão), `longPress` ou `doubleTap`): o servidor executa a ação gravada no perfil para esse gesto. É o que o celular usa. |
| POST | `execute` | Executa uma ação avulsa (`{type, parameters}`). De fora do PC, ações privilegiadas retornam `403`. |
| GET / POST | `layout` | Lê / define o tamanho da grade (`{rows, columns}`). |

### Payload da ação

```json
{ "type": "hotkey", "parameters": { "keys": "^+m" } }
```

Todos os valores de parâmetros são strings. A tabela abaixo é um resumo; a fonte oficial, legível
por máquina, é o [`GET /api/actions/schema`](#action-types-apiactions), que lista cada tipo de ação
com os parâmetros (`fields[].key`), os valores aceitos (`options`) e quando cada campo vale
(`visibleWhen`).

| `type` | Parâmetros |
|---|---|
| `hotkey` | `keys` |
| `launch_app` | `path`, `arguments`? |
| `activatewindow` | `windowName` (título exato da janela) |
| `media` | `command`: `playpause`·`play`·`pause`·`next`·`previous`·`stop`; `sessionId`? |
| `mixer` | `operation`: `toggleMute`·`mute`·`unmute`·`setVolume`·`volumeUp`·`volumeDown`; `processName` **ou** `deviceId` (`default` ou o id de um endpoint); `deviceKind`: `output`·`input`; `volume` (0–100); `step` (1–50) |
| `multi` | `steps`: string com um array JSON `[{"type","parameters","delayMs","if"}]`; `if` é opcional: `{check, value, negate}`, com `check` entre `obs_streaming`·`obs_recording`·`discord_mute`·`discord_deaf`·`toggle_on` (`value` = id do botão)·`app_running`·`app_focused` (`value` = processo)·`time_between` (`value` = `08:00-18:00`)·`weekday` (`value` = `1-5`, 0 = domingo)·`tally_program`·`tally_preview` (`value` = alvo do tally) |
| `discord` | `operation`: `toggleMute`·`mute`·`unmute`·`toggleDeafen`·`joinChannel` (`channelId`)·`disconnect`·`inputVolumeUp/Down`·`outputVolumeUp/Down` (`delta`)·`setInputVolume`·`setOutputVolume` (`value`)·`toggleVoiceMode`·`setVoiceMode` (`mode`: `VOICE_ACTIVITY`·`PUSH_TO_TALK`)·`userMute` (`userId`)·`userVolume` (`userId`, `value` 0–200) |
| `obs` | `operation`: `setScene` (`scene`)·`toggleRecord`·`startRecord`·`stopRecord`·`toggleStream`·`toggleVirtualCam`·`toggleReplayBuffer`·`saveReplay`·`toggleInputMute` (`inputName`) |
| `soundboard` | `operation`: `play`·`stop`; `source`: `myinstants` (`id`, `url`, `title`) ou `discord` (`soundId`, `guildId`) |
| `tuya` | `deviceId`, `code`, `operation`: `toggle`·`set`; `value`, `valueType` |
| `homeassistant` | `operation`: `toggle`·`turn_on`·`turn_off`·`brightness` (`step`)·`scene`·`script`·`display`·`service` (`service` = `domínio.serviço`, `data` em JSON); `entityId` |
| `spotify` | `operation`: `playPause`·`next`·`previous`·`like`·`shuffle`·`repeat`·`volume` (`step`)·`playlist` (`uri`, `shuffleOn`)·`nowPlaying` |
| `twitch` | `operation`: `marker` (`description`)·`clip`·`ad` (`length`)·`chat` (`message`)·`poll` (`question`, `choices` uma por linha, `duration`)·`title` (`title`)·`status` |
| `youtube` | `operation`: `chat` (`message`)·`status` |
| `network` | `protocol`: `osc` (`path`, `args`: `i:1`·`f:0.5`·`s:texto`·`T`·`F`, um por linha)·`udp`·`tcp` (`message`, `encoding`: `text`·`hex`, `ending`: `none`·`lf`·`crlf`·`cr`); `host`, `port`. Privilegiada |
| `tally` | `operation`: `open`·`show` (`target`, da lista em `GET /api/tally/targets`)·`manual_toggle`·`manual_on`·`manual_off` |
| `vmix` | `operation`: `cut`·`fade` (`duration`)·`preview`·`program`·`quickplay`·`toggle_audio` (`input`)·`set_volume` (`input`, `volume`)·`overlay` (`input`, `overlay`)·`overlay_off`·`master_audio`·`master_volume` (`volume`)·`toggle_record`·`toggle_stream`·`toggle_external`·`toggle_multicorder`·`fade_to_black`·`snapshot`·`custom` (`function`, `query`) |
| `companion` | Só o app abre a superfície |
| `mairlist` | `operation`: `on_air_toggle`·`on_air`·`off_air`·`automation_toggle`·`automation_on`·`automation_off`·`next` (`playlist`)·`player_toggle`·`player_start`·`player_stop`·`player_fadeout` (`playlist`, `player`)·`cart` (`cart`)·`cart_stop_all`·`custom` (`command`) |
| `radiodj` | `operation`: `play_track` (`track`, a partir de 1)·`stop`·`pause`·`resume`·`restart`·`play_intro`·`autodj_toggle`·`assisted_toggle`·`input_toggle`·`events_on`·`events_off`·`cart` (`cart`)·`load_playlist`·`load_track` (`id`)·`custom` (`command`, `arg`) |
| `streamerbot` | `action` (id ou nome), `args` (`chave=valor` por linha, ou JSON) |
| `vtubestudio` | `operation`: `hotkey` (`hotkey`: id ou nome)·`model` (`model`: id do modelo) |
| `voicemeeter` | `operation`: `toggle_mute`·`mute`·`unmute`·`set_gain` (`gain` dB)·`adjust_gain` (`step` dB) com `target`: `strip`·`bus` e `index` (1–8)·`macro` (`button`)·`param_set` (`parameter`, `value`)·`param_toggle` (`parameter`) |
| `hue` | `operation`: `toggle`·`on`·`off`·`brightness` (`brightness` %)·`brightness_step` (`step` %) com `target`: `light`·`group` e `id`·`scene` (`scene`) |
| `keylight` | `host` (IP ou IP:porta); `operation`: `toggle`·`on`·`off`·`brightness` (`brightness`)·`brightness_step` (`step`)·`temperature` (`kelvin`)·`temperature_step` (`kelvinStep`) |
| `govee` | `ip`; `operation`: `toggle`·`on`·`off`·`brightness` (`brightness`)·`color` (`color` #RRGGBB)·`temperature` (`kelvin`) |
| `mqtt` | `topic`, `payload`, `qos` (0–2), `retain` (`true`/`false`) |
| `script` | `source`: `inline` (`language`: `powershell`·`python`·`cmd`; `code`) ou `file` (`path`); `arguments` |
| `http` | `method`: `POST`·`GET`·`PUT`·`PATCH`·`DELETE`; `url`; `headers` (um `Nome: valor` por linha); em POST, PUT e PATCH, `contentType` (`application/json`·`application/x-www-form-urlencoded`·`text/plain`) e `body` |
| `timer` | `mode`: `countdown` (`durationMin`)·`stopwatch`·`pomodoro` (`workMin`, `breakMin`)·`counter` (`step`); `operation`: `toggle`·`reset`·`skip`·`increment`·`decrement`; `target`: `self` ou o id de outro botão de timer |
| `windows` | `operation`: `setDefaultAudio` (`deviceKind`: `output`·`input`; `deviceId`; `altDeviceId` para alternar entre dois, ou `none`)·`lock`·`sleep`·`displayOff` |
| `steam` | `appId`: o id numérico do app na Steam (de `GET /api/steam/games`) |
| `plugin` | Experimental, veja [botões de plugin](#plugin-buttons): `plugin` (id do plugin), `action` (UUID da ação). Privilegiada |

`open_profile` e `back` existem só no celular.

## Áudio: `/api/v1/Mixer`, `/api/v1/Media` { #audio }

| Método | Rota | Descrição |
|---|---|---|
| GET | `Mixer/out`, `Mixer/in` | Dispositivos de saída / entrada com suas sessões de app. |
| GET | `Mixer/out/{id}`, `Mixer/in/{id}` | Um dispositivo. |
| PUT | `Mixer/out/{id}`, `Mixer/in/{id}` | `{session, volume?, mute?}`: `session` é o id de um processo, ou `-1` para o dispositivo inteiro. |
| GET | `Media/sessions` | Sessões de mídia, com miniaturas. |
| GET | `Media/sessions/{id}` | Uma sessão. |
| POST | `Media/sessions/{id}/command` | `{command}`. |

Um perfil é `{id, name, rows, columns, isDefault, buttons, autoSwitchApps}`; um botão tem `action`,
`longPressAction` e `doubleTapAction` (cada um `{type, parameters}` ou `null`). A regra das ações
privilegiadas vale para os três.

Botões de dois estados acrescentam `toggle` (bool), `activeAction` (roda no toque que desliga),
`activeLabel`, `activeIconName` e `activeIconBase64`. Botões de informação usam `dynamicType`
(`cpu_monitor`, `memory_monitor`, `gpu_monitor`, `network_monitor`, `clock`, `weather`, `now_playing`,
`command`, `url`, `notifications`, `volume_slider`, `ai_usage`) com `dynamicParameters` (`city`, `units`,
`command`, `url`, `path`, `format`, `interval`, `app`, `target`, `provider`, `show`…); `command` e `url` seguem a regra das
ações privilegiadas. Botões grandes acrescentam `columnSpan` e `rowSpan` (padrão 1; `row`/`column` é a
casa do canto superior esquerdo).

| Método | Caminho | Descrição |
|---|---|---|
| GET | `/api/slider?target=…` | Controle deslizante: `{volume, mute, label, max, text}` atual. `target`: `output`, `input`, `app` (`app`), `obs` (`inputName`), `discord_user` (`userId`), `monitor`, `media`, `tuya` (`deviceId`), `homeassistant` (`entityId`), `hue` (`hueTarget`, `id`), `govee` (`ip`), `keylight` (`host`). `max` é 100, exceto Discord (200) e música (duração em segundos). `404` quando o alvo não existe no momento; `503 {error}` quando a integração não responde. |
| PUT | `/api/slider` | `{target, app, params, volume}` (0 até `max`). Devolve o estado novo. |
| GET | `/api/slider/options?target=tuya\|discord_user` | Lista `{value, label}` de lâmpadas Smart Life com brilho ou de pessoas na call. |

## Biblioteca: backup, Steam, apps { #library }

| Método | Caminho | Descrição |
|---|---|---|
| GET | `/api/backup` | Baixa todos os perfis e temas instalados num `.droiddeck` (zip). |
| POST | `/api/backup` | Restaura um `.droiddeck` (corpo = o arquivo). Perfis e temas com o mesmo id são substituídos. Devolve `{imported, themes}` (quantos perfis e temas entraram). De fora do PC, recusa com `403` se for criar botões privilegiados. |
| GET | `/api/steam/games` | Jogos instalados na Steam (`{value: appId, label: nome}`). |
| GET | `/api/steam/icon/{appId}` | `{iconBase64}`: PNG quadrado recortado da capa do jogo. |
| GET | `/api/system/apps` | Programas com janela visível (para a troca automática de perfil). |
| GET | `/api/system/info` | `{name, version}`: o nome do PC no Windows, usado para identificar os PCs pareados. |
| GET | `/api/info` | Valores atuais dos botões de informação, o que está tocando e os botões de dois estados ligados. |
| GET / POST | `/api/macro`, `/api/macro/start`, `/api/macro/stop` | Gravação de macro pelo teclado. Só do próprio PC (senão `403`); `stop` devolve `{steps}` no formato da multiação. |
| POST | `/api/import/streamdeck` | Importa um `.streamDeckProfile` (corpo = o arquivo, até 50 MB) como perfis novos. Devolve `{profiles, buttons, unsupported, stripped, firstProfileId}`; de fora do PC, botões privilegiados entram sem a ação e `stripped` conta quantos. `400` com `{error}` se não for um perfil do Stream Deck. |
| GET | `/api/share/{profileId}` | `{data, url, qr, images}`: o perfil comprimido num link (`url` é a página de compartilhamento do site com `#data`); `qr` diz se cabe num QR code; `images`, se imagens próprias ficaram de fora. |
| GET | `/api/share/{profileId}/qr` | O link de compartilhamento como QR code em PNG. |
| POST | `/api/share/preview` | `{data}` de um link compartilhado, sem gravar nada. Devolve `{name, buttons, privileged, canKeep}`: `privileged` lista as [ações privilegiadas](../guide/actions.md) do perfil (`label`, `row`, `column`, `gesture`, `type`, `detail`); `canKeep` diz se este cliente pode mantê-las (só o próprio PC). |
| POST | `/api/share/import` | `{data, keepPrivileged}` → salvo como perfil novo. Devolve `{profileId, name, buttons, stripped}`. As ações privilegiadas são removidas, a menos que `keepPrivileged` seja `true` **e** o pedido venha do próprio PC. |

## Temas: `/api/themes` { #themes }

| Método | Caminho | Descrição |
|---|---|---|
| GET | `/api/themes` | Temas instalados, cada um no [formato do arquivo de tema](../guide/appearance.md#theme-files). |
| POST | `/api/themes` | Instala um tema (corpo = o arquivo, até 16 KB). Um tema com o mesmo `id` é substituído. Devolve o tema gravado; `400` com `{error}` diz o que está errado. |
| DELETE | `/api/themes/{id}` | Exclui um tema. `404` se não estiver instalado. |

Temas são só dados, então clientes remotos também podem usar essas rotas. Qual tema usar é escolha de
cada aparelho.

## Pacotes de ícones: `/api/iconpacks` { #icon-packs }

| Método | Caminho | Descrição |
|---|---|---|
| GET | `/api/iconpacks` | [Pacotes de ícones](../guide/actions.md#icon-packs) instalados: `{id, name, author, version, description, url, hasLicense, count, skipped: {unsupported, tooLarge, unsafe, invalid}}`. |
| POST | `/api/iconpacks` | Instala um pacote (corpo = o arquivo, até 100 MB). Mesmo nome e autor = mesmo `id`, substituído. Devolve o resumo do pacote; `400` com `{error}` diz por que foi recusado. |
| GET | `/api/iconpacks/{id}/icons?q=&offset=&limit=` | Uma página de ícones, `{total, offset, items: [{index, name, tags, type}]}`. `q` filtra por nome e etiquetas (todas as palavras). `limit` é 100 por padrão, no máximo 200. |
| GET | `/api/iconpacks/{id}/icons/{index}` | A imagem. Vai com `nosniff`, uma Content-Security-Policy com `sandbox` e como anexo. |
| GET | `/api/iconpacks/{id}/license` | A licença do pacote em texto puro (cortada em 256 KB). `404` se não houver. |
| DELETE | `/api/iconpacks/{id}` | Exclui um pacote. Os botões mantêm as cópias dos ícones. |

Pacotes são só dados, então clientes remotos também podem usar essas rotas.

## Automações: `/api/triggers` { #automations }

| Método | Caminho | Descrição |
|---|---|---|
| GET | `/api/triggers` | A lista de automações. |
| PUT | `/api/triggers` | Troca a lista inteira. Devolve a lista salva. |
| POST | `/api/triggers/{id}/run` | Aperta o botão da automação agora. `404` se a automação ou o botão não existir. |

Uma automação é `{id, name, enabled, event, time, days, app, profileId, buttonId, if}`. `event` é
`schedule` (`time` `HH:mm`, `days` como `1-5`), `app_start` / `app_exit` (`app`), `resume` ou
`startup`, ou `tally_on` / `tally_off` (`target`, da lista em `GET /api/tally/targets`); `if` é uma condição opcional no formato da multiação. Como as automações só apertam botões
salvos, elas seguem as regras com que esses botões foram criados.

## Plugins (experimental): `/api/plugins` { #plugins }

!!! warning "Experimental"
    Rodar plugins do Stream Deck é experimental e vem **desligado**. A API pode mudar. Não há
    promessa de que um plugin de terceiros funcione, e o DroidDeck não tem ligação com o Marketplace
    da Elgato: você instala um arquivo `.streamDeckPlugin` que já tem. Um plugin é um programa que
    roda no seu PC com as permissões da sua conta do Windows: instale só plugins em que você confia.

O que funciona: plugins em Node.js e `.exe` com ações de tecla (`Keypad`) e de [dial](#plugin-dials)
(`Encoder`). Não funciona: plugins antigos em HTML, deep links e pacotes protegidos (criptografados). Plugins em
Node.js usam o Node.js instalado no PC (20 ou mais novo, ou o que o manifest pedir, se for mais
novo); o DroidDeck não baixa um. O host se apresenta como Stream Deck 7.1.

Tudo o que muda alguma coisa, e os logs, só funciona **no próprio PC** (nos outros, `403`,
inclusive celulares no cabo USB). Com o recurso desligado, nenhum processo nem socket de plugin é
aberto.

| Método | Caminho | Só no PC | Descrição |
|---|---|---|---|
| GET | `/api/plugins` | não | `{experimental: true, enabled, node: {found, version} ou null (null desligado), plugins: [Plugin]}`. |
| PUT | `/api/plugins/settings` | sim | `{enabled}`: liga ou desliga o recurso. Devolve o mesmo que `GET /api/plugins`. |
| POST | `/api/plugins` | sim | Instala um `.streamDeckPlugin` (corpo = o arquivo, até 100 MB; com uma pasta `*.sdPlugin` dentro). O mesmo UUID de plugin atualiza e mantém as configurações. Devolve o `Plugin`; `400 {error}` diz por que foi recusado (também com o recurso desligado). |
| PUT | `/api/plugins/{id}` | sim | `{enabled}`: liga ou desliga um plugin. Desligar encerra o processo antes de responder. |
| DELETE | `/api/plugins/{id}` | sim | Encerra e desinstala, **apagando as configurações guardadas**. Os botões continuam nos perfis. |
| POST | `/api/plugins/{id}/restart` | sim | Reinicia e zera a contagem de falhas. |
| POST | `/api/plugins/{id}/profiles` | sim | `{name}` (`Profiles[].Name` do manifest): instala um [perfil que vem com o plugin](../guide/plugins.md#bundled-profiles) e devolve `{profileId}` (a primeira página). Já instalado e inteiro, devolve o mesmo id. `404` sem o plugin, `400 {error}` se o perfil não existe ou não pode ser lido. Recusa pedidos com `Forwarded` ou `X-Forwarded-For`. Manda `ReceiveDeckUpdate`. |
| GET | `/api/plugins/{id}/logs` | sim | `{lines, pluginLog}`: linhas recentes do DroidDeck, a saída do processo e o `logMessage` do plugin; e o fim do arquivo `logs/*.log` mais novo que o plugin escreve (o SDK oficial só informa ali os erros de inicialização). |
| POST | `/api/plugins/inspector` | sim | `{buttonId, slot, plugin, action}`: abre a [tela de configuração](#plugin-inspector) de um botão **salvo**. Devolve `{id, url}`. `404` se o botão salvo não tiver essa ação de plugin nesse gesto, `400` se não der para abrir, `429` com telas demais abertas. |
| GET | `/api/plugins/inspector/{id}` | sim | `200` enquanto a sessão está aberta, `404` depois que acabou. |
| DELETE | `/api/plugins/inspector/{id}` | sim | Fecha a sessão. |
| GET | `/api/plugins/options/plugins` | não | `[{value, label}]` para o editor de botões. |
| GET | `/api/plugins/options/actions?plugin={id}` | não | `[{value, label}]`: as ações do plugin que um botão pode usar. |

Um `Plugin` é `{id, name, version, author, description, runtime: "node" ou "native", requiredNode,
enabled, status, error, buttons, icon, actions, profiles}`. `status` é `disabled`, `stopped` (nenhum botão o
usa, ou está esperando para reiniciar), `starting`, `running`, `failed` (desistiu; `error` diz por
quê) ou `unsupported` (não dá para carregar). `error` segue o `Accept-Language`. Cada ação é
`{id, name, tooltip, icon, controllers, supported, hasPropertyInspector, listed, states,
supportedInMultiActions, stateNames, dial}`; `supported` fala de teclas (falso em ações só de dial)
e `dial`, de dials. Ícones são data URIs.
`profiles` é `[{name, installed, requested}]` (`requested`: o plugin pediu o perfil sem ele estar
instalado).

### Botões de plugin { #plugin-buttons }

Um botão usa uma ação de plugin como qualquer outro tipo:

```json
{ "type": "plugin", "parameters": { "plugin": "com.example.counter", "action": "com.example.counter.increment" } }
```

- É uma [ação privilegiada](#acoes-privilegiadas): outros aparelhos apertam, movem e copiam um botão
  salvo, mas não criam um nem mudam o plugin ou a ação que ele roda.
- Só roda a partir de um botão salvo: pelo `press` (automações inclusive), por `HoldPlugin` no hub,
  ou como passo da multi-ação salva nele. **Não** roda pelo `execute`.
- Cada botão + gesto é uma instância própria do plugin, com configurações próprias. O `press` manda
  `keyDown` seguido na hora de `keyUp`, em qualquer gesto; para segurar, veja
  [abaixo](#plugin-hold).
- Num **passo de multi-ação**, os parâmetros são `plugin`, `action`, `instance` (id do passo, até 40
  caracteres `A-Z a-z 0-9 _ -`: separa as configurações de passos iguais; sem ele vale a ordem entre
  os iguais) e, em ações de vários estados, `state`. A instância recebe `isInMultiAction: true` sem
  `coordinates`, e `keyDown`/`keyUp` levam `userDesiredState` quando a ação tem mais de um estado (0 se
  `state` faltar). Ações com `SupportedInMultiActions: false` são ignoradas. No endpoint
  `inspector`, o `slot` de um passo é `{gesto}:i-{instance}`, por exemplo `tap:i-abc123`.
- Um plugin só roda enquanto algum botão salvo o usa. Enquanto roda, **todos** os botões salvos dele
  contam como visíveis, em todos os perfis, com ou sem um celular mostrando. `coordinates` são a
  linha e a coluna do botão no perfil dele, então dois perfis podem informar as mesmas coordenadas.
  Há um único dispositivo virtual, com o tamanho de grade do celular.
- Se cair, é reiniciado com esperas crescentes (1 a 16 s) e desiste na sexta falha seguida.
- `openUrl` abre o endereço **no PC**, só `http` e `https`, no máximo um a cada 2 s, 5 por minuto
  por plugin e 10 por minuto no total.

**Configurações** (por botão e por plugin) podem ter tokens de contas. Ficam só no PC, cifradas, e
nunca fazem parte de um perfil: não vão para o celular, e **backup e link de compartilhamento não as
incluem** (levam só os ids do plugin e da ação). Copiar um botão com `buttons/copy` copia as
configurações no próprio PC; mover as mantém. As configurações de um botão apagado são guardadas por
30 dias, então restaurar um backup no mesmo PC as traz de volta. Um perfil restaurado em outro PC
começa com as configurações vazias.

### Segurar { #plugin-hold }

Métodos do hub SignalR, todos só com o id do botão (a ação é sempre a do perfil salvo):

| Método | O que faz |
|---|---|
| `HoldPlugin(buttonId)` | `keyDown` agora. Num botão de dois estados, alterna o estado e escolhe a ação, como o `press`. |
| `KeepPlugin(buttonId)` | "Continuo segurando": mande a cada 3 s. Sem isso por 10 s, o PC solta. |
| `ReleasePlugin(buttonId)` | `keyUp`, quando o último cliente que segura soltar. |

Só use se o `ReceivePluginState` trouxer `hold: true` (um PC antigo não tem esses métodos: use o
`press`) e só segure um botão em que tudo o que o toque roda é de plugin e que não tem toque longo nem
duplo. Se o botão salvo não se encaixa na regra, `HoldPlugin` vale como um `press` comum. Uma conexão
que cai solta o que ela segurava, e um aperto dura no máximo 10 minutos. As demais regras estão no
[guia](../guide/plugins.md#hold).

### Dials { #plugin-dials }

Um botão é um dial quando a ação do **toque** tem `"controller": "Encoder"` nos parâmetros (faz parte
da ação, então é [privilegiado](#privileged-actions) como o resto dela). `longPressAction`,
`doubleTapAction`, `toggle` e passos de multi-ação não se aplicam. O `press` envia `dialDown` e em
seguida `dialUp`. Para usar como dial, só quando `ReceivePluginState` trouxer `dials: true`:

| Método do hub | O que faz |
|---|---|
| `HoldPlugin(buttonId)` / `KeepPlugin` / `ReleasePlugin` | `dialDown` e `dialUp`, com as regras de [segurar](#plugin-hold). |
| `RotatePlugin(buttonId, ticks)` | `dialRotate`. Positivo é no sentido horário; limitado a ±24 por chamada. Quem decide o `pressed` é o PC. |
| `TouchPlugin(buttonId, x, y, hold)` | `touchTap` em `tapPos` (`x` de 0 a 199, `y` de 0 a 99, limitados). |

Cada conexão pode mandar cerca de 40 `RotatePlugin` + `TouchPlugin` por segundo (rajadas de 60); o
resto é descartado. Some os giros no cliente e envie cerca de 20 vezes por segundo.

No `Look` de um dial há também `dial` (só com o plugin rodando): `{items, background, triggers}`. Os
`items` são desenhados de baixo para cima numa área de 200 × 100; cada um é
`{key, type, x, y, width, height, zOrder, opacity, background}` mais, para `text`:
`{text, color, alignment, fontSize, fontWeight, overflow}`; para `pixmap`: `{image}` (data URI ou
nulo); para `bar` e `gbar`: `{value, min, max, subtype, borderWidth, barHeight, barBackground,
barFill, barBorder}`. Cores são `#rrggbb`, `transparent` ou um degradê `0:#rrggbb,1:#rrggbb`; nulo é
o padrão. `background` é uma imagem atrás dos itens. `triggers` é `{rotate, push, touch, longTouch}`
(cada um pode ser nulo) ou nulo. `title` e `image` do `Look` continuam preenchidos (o título e o ícone
do dial), para clientes que não desenham dials. Em `actions`, `dial` diz se a ação pode ser colocada
num dial; o endpoint de opções de campo só lista ações de tecla.

### Property Inspector { #plugin-inspector }

A tela de configuração de uma ação (HTML do plugin: o `PropertyInspectorPath` da ação, ou o do
plugin) é código de terceiros não confiável. Ela **não** é servida pela origem da API. Um segundo
servidor escuta só em `127.0.0.1`, numa porta escolhida pelo Windows (nunca a 4787), e só depois que a
primeira sessão é aberta. As rotas acima também recusam pedidos com `Forwarded` ou `X-Forwarded-For`.

- Uma **sessão** vale para um botão salvo + gesto. A `url` tem o segredo de 256 bits dela
  (`http://127.0.0.1:{porta}/pi/{segredo}/{caminho}`). Ela acaba quando o WebSocket fecha, se ninguém
  conectar em 30 s, no `DELETE`, e quando o plugin é desativado, atualizado, desinstalado,
  reiniciado ou para, o recurso é desligado, ou o botão é removido ou troca de plugin ou de ação. No
  máximo 8 abertas; abrir de novo o mesmo botão substitui a sessão dele.
- Os **arquivos** vêm só da pasta daquele plugin, só no caminho com o segredo, só com estas
  extensões: `html htm css js mjs png jpg jpeg gif webp svg ico woff woff2 ttf otf`; nada numa pasta
  `logs`, sem listagem, sem links nem junções. O cabeçalho `Host` precisa ser exatamente
  `127.0.0.1:{porta}`.
- Os **textos traduzidos** são os únicos `.json` entregues: `en de es fr ja ko zh_CN zh_TW` +
  `.json`, só na raiz do plugin, até 1 MB. A resposta não é o arquivo: é `{"Localization": {...}}`,
  remontado do objeto `Localization` dele, só com textos e objetos aninhados. Sem esse objeto, `404`.
- As respostas levam `nosniff`, `Referrer-Policy: no-referrer`, `Cache-Control: no-store`,
  `Access-Control-Allow-Origin: null` (módulos e fontes precisam) e uma CSP com
  `sandbox allow-scripts allow-forms`, então a página tem origem opaca mesmo se for aberta direto;
  `default-src 'none'`; scripts, estilos, imagens, fontes e mídia só do caminho da própria sessão
  (mais scripts e estilos na própria página, e `data:`); `connect-src` só o WebSocket deste servidor
  e o caminho da própria sessão (`fetch` / `XMLHttpRequest` com as regras de arquivos acima);
  `form-action 'none'`; e `frame-ancestors` só `http://localhost` e `http://127.0.0.1` na porta do
  configurador.
- Antes de qualquer script da página (logo depois do doctype), o DroidDeck põe um script fixo,
  `~droiddeck/shim.js`, sem segredo nenhum. Ele coloca no lugar de `localStorage` e `sessionStorage`
  versões em memória (nada persiste) e um `document.cookie` sem efeito, e transforma `window.open` e
  cliques em links `http`/`https` na mensagem `openUrl` da própria tela, enviada pelo WebSocket
  registrado (`window.open` devolve `null`; um clique que a página cancela com `preventDefault` no
  elemento ou no documento é deixado em paz). Ele não acrescenta permissão ao sandbox nem comando ao
  servidor. Ele também troca um `new WebSocket("ws://localhost:{porta}")` na porta deste servidor
  por `127.0.0.1`: a CSP, o `Host` aceito e o endereço escutado não mudam (liberar `localhost`
  deixaria o navegador tentar `[::1]`, onde o DroidDeck não escuta).
- O DroidDeck também acrescenta à página de entrada um script pequeno que chama
  `connectElgatoStreamDeckSocket(port, uuid, "registerPropertyInspector", info, actionInfo)` depois
  que ela carrega. O `uuid` é o segredo da sessão. O WebSocket é `ws://127.0.0.1:{porta}` com
  `Origin: null`; a primeira mensagem, em até 5 s, precisa ser o registro. Uma conexão por sessão.
  Mensagens acima de 320 KB a fecham; acima de 50 por segundo (rajadas de 200) a leitura desacelera.
- Aceitos da tela: `getSettings`, `setSettings` (64 KB), `getGlobalSettings`, `setGlobalSettings`
  (256 KB), `sendToPlugin` (256 KB), `openUrl` (mesmas regras dos plugins), `logMessage`,
  `getResources` e `setResources` (textos guardados com o botão, com os [limites](../guide/plugins.md#resources);
  nenhum arquivo é lido). O resto é ignorado, assim como `context` e
  `action`: toda mensagem vale para o botão e o plugin da própria sessão.
- A tela recebe `didReceiveSettings`, `didReceiveGlobalSettings`, `didReceiveResources` e
  `sendToPropertyInspector`. O plugin recebe `propertyInspectorDidAppear`,
  `propertyInspectorDidDisappear`, `sendToPlugin`, e `didReceiveSettings` /
  `didReceiveGlobalSettings` (sem `id`) para o que for mudado na tela.
- O configurador a mostra num `<iframe sandbox="allow-scripts allow-forms">`, não ouve `postMessage`
  dela e a fecha se o quadro carregar uma segunda página. O que a tela não consegue fazer está no
  [guia](../guide/plugins.md#settings-screen-limits).

### Visual ao vivo { #plugin-look }

O título, a imagem e o estado que um plugin dá às teclas nunca são gravados no perfil. Chegam pelo
SignalR (e `GET /api/actions/state/plugin` devolve o mesmo que `ReceivePluginState`):

| Evento | Conteúdo |
|---|---|
| `ReceivePluginState` | `{enabled, hold, dials, buttons: {buttonId: {slot: Look}}}` (`hold: true`: o PC aceita [segurar](#plugin-hold); `dials: true`: tem [dials](#plugin-dials)): o estado inteiro, ao conectar e quando o recurso é ligado ou desligado. |
| `ReceivePluginLook` | `{buttonId, slot, look}`: uma tecla mudou. `look: null` a remove. |
| `ReceivePluginFeedback` | `{buttonId, slot, kind}`: `ok` ou `alert`, para piscar rapidamente. Não faz parte do estado. |

`slot` é `tap`, `longPress`, `doubleTap` ou `active` (a ação do estado ligado de um botão de dois
estados). Um `Look` é `{plugin, action, title, image, state, showTitle, titleAlignment, titleColor,
fontSize, status, dial}` (`dial`: veja [dials](#plugin-dials)):

- Mostre a cara do slot `tap` (do `active` enquanto um botão de dois estados está ligado, se houver).
- `title` é o título do plugin ou o padrão do manifest, ou `null`. Se o usuário deu um rótulo ao
  botão, mostre o rótulo. `showTitle: false` esconde o título do plugin.
- `image` é um data URI ou `null`: um PNG de no máximo 144 × 144, um WEBP pequeno ou um SVG limpo
  (até 128 KB). Trate como conteúdo não confiável.
- `status` é `running`, `starting`, `stopped`, `failed` ou `unavailable` (não instalado, desligado
  ou uma ação que não roda aqui). Fora de `running`, o visual é o padrão do manifest.
- Cada tecla é enviada no máximo cerca de 5 vezes por segundo; os quadros intermediários de uma
  animação são descartados.

## Tipos de ação: `/api/actions` { #action-types-apiactions }

| Método | Caminho | Descrição |
|---|---|---|
| GET | `schema` | Todos os tipos de ação, com título, ícone, categoria e campos. O editor monta o formulário a partir disto. |
| GET | `state/{type}` | Estado ao vivo atual de um tipo (o mesmo conteúdo do evento SignalR dele). |
| GET | `timer/targets` | Botões de timer que outro botão pode controlar. |
| GET | `windows/audio-devices?kind=output\|input` | Dispositivos de áudio ativos (`{value, label}`). |

O schema é a fonte oficial dos parâmetros das ações: o editor do app monta os formulários a partir
dele, então um tipo de ação ou campo novo aparece aqui primeiro. Os textos seguem o
`Accept-Language`. Uma resposta resumida:

```json
[
  {
    "type": "steam",
    "title": "Jogo da Steam",
    "icon": "sports_esports",
    "category": "Sistema",
    "privileged": false,
    "stateful": false,
    "editor": "steam",
    "stateEvent": null,
    "fields": [
      {
        "key": "appId",
        "label": "Jogo",
        "kind": "select",
        "required": true,
        "optionsSource": "/api/steam/games",
        "visibleWhen": null
      }
    ]
  }
]
```

## Integrações

| Prefixo | Endpoints |
|---|---|
| `/api/discord` | `POST config` `{clientId, clientSecret}` · `POST connect` · `GET state` · `GET guilds` · `GET channels/{guildId}` · `GET voice-channel` · `POST mute` · `POST deafen` · `GET soundboard-sounds` · `POST play-soundboard` |
| `/api/obs` | `POST config` `{host, port, password}` · `POST connect` · `GET state` · `GET scenes` · `GET audio-inputs` · `GET sources` · `GET scene-items?scene=` · `GET filters?source=` |
| `/api/Soundboard` | `GET search?q=` · `GET trending` · `POST play` · `POST stop` · `GET state` · `GET devices` · `GET/POST config` |
| `/api/tuya` | `POST pair/start` `{userCode}` · `POST pair/poll` (410 quando o QR expirou) · `GET state` · `POST connect` · `POST devices/refresh` · `POST command` `{deviceId, code, value}` |
| `/api/govee` | `GET devices`: procura na rede os aparelhos Govee com Controle LAN (cerca de 2 s); lista de `{value: ip, label}` |
| `/api/tally` | `GET targets`: o que a tela de tally pode acompanhar agora, em `{value, label}` |
| `/api/companion` | `GET keys`: `{connected, columns, rows, keys}`, com as teclas atuais da superfície |
| `/api/integrations/{nome}` | `homeassistant`, `spotify`, `twitch`, `youtube`, `hue`, `mqtt`, `streamerbot`, `vtubestudio`, `vmix`, `companion`, `mairlist`, `radiodj`. `GET` estado `{connected, configured, account, message, loginPending, userCode, verificationUri, redirectUri, fields}` · `POST` os campos da configuração (conecta ou abre o login no navegador do PC) · `DELETE` esquece a conta · `GET options/{lista}` (`entities?operation=`, `playlists`, Hue `items?target=`·`scenes`, Streamer.bot `actions`, vMix `inputs`, VTube Studio `hotkeys`·`models`) · `GET callback` (retorno do OAuth, sem chave da API) |

As respostas seguem o `Accept-Language` do pedido: com `en`, tipos de ação, rótulos dos campos e
mensagens de erro vêm em inglês.

## Hub SignalR: `/deckHub` { #signalr-hub }

Conecte com `?access_token=<key>`. O hub só envia eventos; os comandos passam pelo REST. A exceção é
`SetLanguage("en")`, que troca o idioma dos textos que o PC monta (erros dos botões de informação).
O idioma inicial vem de `?lang=pt|en|es` ou, sem ele, do `Accept-Language`.

| Evento | Payload |
|---|---|
| `ReceiveSystemStats` | `{cpuUsage, ramUsage, ramTotal, ramAvailable, netUpKBps, netDownKBps, gpuUsage, disks}`: a cada segundo. `disks` é `[{name: "C:", label, totalBytes, freeBytes}]` e é lido a cada 30 s |
| `ReceiveMediaStatus` | `{playing}` |
| `ReceiveMediaState` | `{sessionId, command, playing}` |
| `ReceiveVolumeChange` | `{deviceId, type, data}` |
| `ReceiveMuteState` | `{processName, muted}` |
| `ReceiveDeckUpdate` | `{profileId}` |
| `ReceiveThemesUpdate` | `{id}`: um tema foi instalado ou excluído; `id` é nulo depois de restaurar um backup |
| `ReceiveLayoutUpdate` | `{rows, columns}` |
| `ReceiveDiscordState` | Conexão, mudo/ensurdecido, canal, volumes, modo de voz, participantes |
| `ReceiveObsState` | Conexão, cena atual, gravação/transmissão/câmera virtual/replay, cenas, entradas de áudio |
| `ReceiveTuyaState` | Conexão, push, dispositivos com status e funções |
| `ReceiveTuyaDeviceState` | `{deviceId, status}`: só os valores alterados |
| `ReceiveHueState`, `ReceiveMqttState`, `ReceiveStreamerBotState`, `ReceiveVTubeStudioState` | `{connected}` (o VTube Studio manda também `model`) |
| `ReceiveTimerState` | `{buttonId: {mode, running, finished, elapsedMs, durationMs, count, phase, cycles}}`: a cada mudança |
| `ReceiveWindowsState` | `{defaultOutput, defaultInput}`: ids dos dispositivos de áudio padrão |
| `ReceiveAutoProfile` | `{profileId, app}`: perfil do app em foco; `profileId` nulo quando o app não tem perfil |
| `ReceivePlaybackState` | `{playing, title}`: soundboard |
| `ReceiveButtonToggles` | `{buttonId: true}`: botões de dois estados ligados |
| `ReceiveInfoState` | `{buttonId: {text, sub, code, isDay, error}}`: botões de clima, comando e URL |
| `ReceiveNowPlaying` | `{title, artist, playing, thumbnailBase64}` |
| `ReceivePluginState`, `ReceivePluginLook`, `ReceivePluginFeedback` | Experimental, veja [visual ao vivo dos plugins](#plugin-look) |
| `ReceivePluginProfile` | Experimental: `{plugin, profileId}`. Um plugin pediu para abrir um [perfil dele](../guide/plugins.md#bundled-profiles); `profileId` nulo = voltar ao que estava aberto, só se a última troca veio desse plugin |
| `ReceiveHomeAssistantState` | `{connected, entities: {id: {state, name, unit, brightness, color}}}`: entidades usadas nos botões |
| `ReceiveSpotifyState` | `{connected, account, playing, track, artist, liked, shuffle, repeat, volume, device, coverBase64}` |
| `ReceiveTwitchState`, `ReceiveYouTubeState` | `{connected, account, live, viewers, title}` |

Ao conectar, o novo cliente recebe o estado atual do Discord, do layout, do OBS e da Tuya.

## Descoberta: UDP 7573 { #discovery }

Envie o texto ASCII `DroidDeckDiscoveryRequest` em broadcast para a porta 7573. O servidor responde
com `{"ip": "...", "name": "<machine name>"}`. A descoberta nunca retorna a chave de API.

## URI de pareamento

`droiddeck://pair?ip=<ip>&port=4787&key=<key>`
