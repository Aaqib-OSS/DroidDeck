using System.IO;
using System.Threading.Tasks;
using DroidDeck.Hubs;
using DroidDeck.Lib;
using DroidDeck.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

namespace DroidDeck.Controllers
{
    /// <summary>
    /// Temas de cores instalados no PC (ver ThemeService). Sao so dados, entao o celular
    /// tambem pode instalar e excluir. Qual tema usar e escolha de cada aparelho.
    /// </summary>
    [ApiController]
    [Route("api/themes")]
    public class ThemesController : ControllerBase
    {
        private readonly ThemeService _themes;
        private readonly IHubContext<DeckHub> _hub;

        public ThemesController(ThemeService themes, IHubContext<DeckHub> hub)
        {
            _themes = themes;
            _hub = hub;
        }

        [HttpGet]
        public IActionResult List() => Ok(_themes.List());

        /// <summary>
        /// Instala um tema (corpo = o arquivo). Um tema com o mesmo id e substituido.
        /// Devolve o tema como ficou gravado.
        /// </summary>
        [HttpPost]
        public async Task<IActionResult> Import()
        {
            // Le ate um byte alem do limite: o suficiente para recusar sem carregar o resto.
            var buffer = new byte[ThemeService.MaxSize + 1];
            var length = await Request.Body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false);

            ThemeDefinition theme;
            try
            {
                theme = ThemeService.Parse(buffer[..length]);
                _themes.Save(theme);
            }
            catch (LocalizedException ex) { return BadRequest(new { error = L.Message(ex) }); }

            await _hub.Clients.All.SendAsync("ReceiveThemesUpdate", new { id = theme.Id });
            return Ok(theme);
        }

        [HttpDelete("{id}")]
        public async Task<IActionResult> Delete(string id)
        {
            if (!_themes.Delete(id)) return NotFound();
            await _hub.Clients.All.SendAsync("ReceiveThemesUpdate", new { id });
            return Ok();
        }
    }
}
