using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DroidDeck.Hubs;
using DroidDeck.Lib;
using DroidDeck.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

namespace DroidDeck.Controllers
{
    /// <summary>Compartilhar um perfil por link ou QR, e importar de um link (ver ProfileShare).</summary>
    [ApiController]
    [Route("api/share")]
    public class ShareController : ControllerBase
    {
        private readonly StreamDeckConfigService _config;
        private readonly IHubContext<DeckHub> _hub;

        public ShareController(StreamDeckConfigService config, IHubContext<DeckHub> hub)
        {
            _config = config;
            _hub = hub;
        }

        [HttpGet("{profileId}")]
        public IActionResult Get(string profileId)
        {
            var profile = _config.GetProfile(profileId);
            if (profile == null) return NotFound();
            var data = ProfileShare.Encode(profile);
            return Ok(new
            {
                data,
                url = ProfileShare.SiteUrl + "#" + data,
                // QR comporta ~2,9 KB; acima disso so o link.
                qr = data.Length + ProfileShare.SiteUrl.Length < 2800,
                images = profile.Buttons.Any(b => b.IconBase64 != null || b.ActiveIconBase64 != null),
            });
        }

        [HttpGet("{profileId}/qr")]
        public IActionResult Qr(string profileId)
        {
            var profile = _config.GetProfile(profileId);
            if (profile == null) return NotFound();
            var url = ProfileShare.SiteUrl + "#" + ProfileShare.Encode(profile);
            return File(PairingInfo.BuildQrPng(url, 6), "image/png");
        }

        public class ImportRequest
        {
            public string? Data { get; set; }

            /// <summary>
            /// Manter as acoes que executam codigo. So vale para pedido do proprio PC; sem
            /// marcar, o perfil entra sem elas.
            /// </summary>
            public bool KeepPrivileged { get; set; }
        }

        /// <summary>O que ha no link, antes de importar: nada e gravado.</summary>
        [HttpPost("preview")]
        public IActionResult Preview([FromBody] ImportRequest request)
        {
            Models.DeckProfile profile;
            try { profile = ProfileShare.Decode(request.Data ?? ""); }
            catch (InvalidDataException ex) { return BadRequest(new { error = L.Message(ex) }); }

            return Ok(new
            {
                name = profile.Name,
                buttons = profile.Buttons.Count,
                privileged = ActionPolicy.DescribePrivileged(profile),
                canKeep = ActionPolicy.IsLocal(HttpContext.Connection),
            });
        }

        /// <summary>
        /// Importa o perfil de um link como perfil novo. Botoes que executam codigo entram sem
        /// a acao, a menos que o proprio PC peca para mante-las (o link vem de qualquer um).
        /// </summary>
        [HttpPost("import")]
        public async Task<IActionResult> Import([FromBody] ImportRequest request)
        {
            Models.DeckProfile profile;
            try { profile = ProfileShare.Decode(request.Data ?? ""); }
            catch (InvalidDataException ex) { return BadRequest(new { error = L.Message(ex) }); }

            var keep = request.KeepPrivileged && ActionPolicy.IsLocal(HttpContext.Connection);
            var stripped = keep ? 0 : ActionPolicy.StripPrivileged(profile);

            _config.SaveProfile(profile);
            await _hub.Clients.All.SendAsync("ReceiveDeckUpdate", new { profileId = profile.Id });
            return Ok(new { profileId = profile.Id, name = profile.Name, buttons = profile.Buttons.Count, stripped });
        }
    }
}
