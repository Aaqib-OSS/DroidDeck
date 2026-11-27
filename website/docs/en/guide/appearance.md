# Appearance

The phone app has its own look settings, under **⚙️ Settings → Appearance**. Changes apply right away and
are saved on the phone, so each phone can have a different look.

![Deck with the Neon theme](../../assets/screenshots/deck-neon.png)

## Themes

A theme sets the background, colours and button style of the whole app in one tap:

| Theme | Look |
|---|---|
| **Classic** | Dark grey with blue, solid buttons (the original look). |
| **Neon** | Navy blue, double frame with a cut corner. |
| **OLED** | Pure black with outlined buttons. Saves battery on OLED screens. |
| **Amber** | Warm dark tones with amber, solid buttons. |
| **Synthwave** | Deep purple with magenta, double frame. |

![Appearance screen: themes, accent colour and button style](../../assets/screenshots/appearance-themes.png)

On top of the theme you can change:

- **Mode** — *System* follows the phone's light/dark setting; *Light* and *Dark* force
  one. The themes above describe the dark look; the light one is derived from the accent
  colour.
- **Accent color** — the colour of switches, links and highlights. *From theme* keeps
  the theme's own.
- **Button style** — *Solid* (filled with the button's colour), *Outline* (border
  in the button's colour) or *Frame* (double frame with a coloured corner). *From theme* keeps the theme's
  own.

In the *Outline* and *Frame* styles the colour you pick for a button in the configurator becomes the
colour of its icon and corner instead of its fill. Neutral colours, like the editor's default grey, stay
white.

![Deck with the OLED theme and amber accent](../../assets/screenshots/deck-oled.png)

## Theme files { #theme-files }

Besides the built-in themes, you can install your own, or ones other people made. A theme is a
`.json` file with colors and a button style. It is only data: nothing in it runs.

Under **Theme**:

- **Import theme** installs a file on the PC and applies it to the current device. Choosing a file
  works in the browser (the PC configurator, for instance), not in the Android app. Installed themes
  then show up next to the built-in ones on every device paired with that PC. Importing a theme with
  the same `id` as an installed one replaces it.
- **Export current look** saves the theme in use, with your accent color and button style, as a new
  theme file. In the browser it is downloaded; on the phone, Android's share sheet opens.
- The trash icon under an installed theme deletes it from the PC.

Each device keeps a copy of the installed theme it is using, so it stays on when the PC is off. If
the theme is deleted on the PC, or you switch to a PC that doesn't have it, the device keeps using
its copy and the Appearance screen says so, until you pick another theme. When the theme changes on
the PC, the copy is updated.

As with the built-in themes, the colors apply to the dark look; the light one only uses the accent.
If text would be hard to read, the screen warns you, but the theme can still be used. Themes are
included in the [backup](profiles.md#backup).

### Format

```json
{
  "format": 1,
  "id": "rose-night",
  "name": "Rose night",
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

| Field | Required | Meaning |
|---|---|---|
| `format` | yes | Format version: `1`. A file with a higher number is refused until DroidDeck is updated. |
| `id` | yes | Identifies the theme and names its file on the PC: 1 to 64 characters among `a-z`, `0-9`, `-` and `_`, starting with a letter or digit. The built-in ids (`classico`, `neon`, `oled`, `ambar`, `synthwave`) and Windows device names (`con`, `nul`, `com1`…) are reserved. |
| `name` | yes | Name shown in the app, 1 to 40 characters. It isn't translated. |
| `colors.accent` | yes | Switches, links and highlights. |
| `colors.background` | yes | Screen background. |
| `colors.surface` | yes | Cards, dialogs and panels. |
| `colors.tile` | yes | Buttons without a color of their own. |
| `colors.outline` | yes | Frames and outlines; also tints the surface steps. |
| `colors.active` | no | "On" color of buttons without an active color of their own. Default: dark red. |
| `colors.foreground` | no | Button icons and text. Default: white; in the *Solid* style, black or white depending on the fill. In *Solid* it applies to buttons without a color of their own. |
| `tileStyle` | yes | `solid`, `outline` or `frame`. |

Colors are written as `#RRGGBB`. The file can have up to 16 KB, unknown fields are ignored, and the
PC holds up to 100 themes. The app text color is not part of the theme (it is light in the dark
look), so use a dark `background` and `surface`.

## Language

**Language** picks the app's language: **Automatic** (the phone's), **Português**, **English** or **Español**. Action
types and messages from the PC follow the same language.

## Follow the focused app

**Follow the focused app** lets this phone switch profiles on its own when a
program with its own profile gets focus on the PC (see [Profiles](profiles.md#auto-switch)). On by default.

## Vibration

**Vibrate on tap** gives a short buzz when you touch a button, like a physical key:
*Off*, *Light*, *Medium* or *Strong*. When a timer ends the phone
gives a strong buzz, unless vibration is off.

## Deck only

**Deck only** hides the audio tab: the app opens straight into the deck, in full screen, with no tabs
at the bottom. Handy for a phone that sits on the desk as a dedicated deck.

![Live preview and the Deck only switch](../../assets/screenshots/appearance-top.png)

To reach the settings again, tap the full-screen button in the bottom-right corner: the top bar comes
back with the **⚙️** button.

**Reset** in the top-right corner of the Appearance screen goes back to the default theme.
