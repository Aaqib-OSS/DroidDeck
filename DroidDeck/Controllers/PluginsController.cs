using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DroidDeck.Lib;
using DroidDeck.Plugins;
using DroidDeck.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DroidDeck.Controllers
{
    /// <summary>
    /// Plugins do Stream Deck (experimental, ver PluginManager). Um plugin roda codigo de
    /// terceiros no PC: ligar o recurso, instalar, desinstalar, ligar, desligar, reiniciar e
    /// ler logs (que podem ter dados de contas) so pelo proprio PC.
    /// </summary>
    [ApiController]
    [Route("api/plugins")]
    public class PluginsController : ControllerBase
    {
        private readonly PluginManager _plugins;

        public PluginsController(PluginManager plugins) => _plugins = plugins;

        public class EnabledRequest
        {
            public bool Enabled { get; set; }
        }

        [HttpGet]
        public IActionResult Get() => Ok(_plugins.Overview());

        [HttpPut("settings")]
        public async Task<IActionResult> SetFeature([FromBody] EnabledRequest request)
        {
            if (!IsLocalRequest) return OnlyOnPc();
            await _plugins.SetEnabledAsync(request.Enabled);
            return Ok(_plugins.Overview());
        }

        /// <summary>Instala ou atualiza um plugin (corpo = o arquivo .streamDeckPlugin).</summary>
        [HttpPost]
        [RequestSizeLimit(PluginPackageLimits.MaxArchiveSize + 1)]
        public async Task<IActionResult> Install()
        {
            if (!IsLocalRequest) return OnlyOnPc();
            try
            {
                const long max = PluginPackageLimits.MaxArchiveSize;
                if (Request.ContentLength > max) throw PluginPackage.TooLarge(max);
                await using var upload = _plugins.CreateUploadFile();
                var buffer = new byte[81920];
                int read;
                while ((read = await Request.Body.ReadAsync(buffer, HttpContext.RequestAborted)) > 0)
                {
                    if (upload.Length + read > max) throw PluginPackage.TooLarge(max);
                    await upload.WriteAsync(buffer.AsMemory(0, read), HttpContext.RequestAborted);
                }
                upload.Position = 0;
                return Ok(await _plugins.InstallAsync(upload));
            }
            catch (LocalizedException ex) { return BadRequest(new { error = L.Message(ex) }); }
        }

        [HttpPut("{id}")]
        public async Task<IActionResult> SetEnabled(string id, [FromBody] EnabledRequest request)
        {
            if (!IsLocalRequest) return OnlyOnPc();
            return await _plugins.SetPluginEnabledAsync(id, request.Enabled) ? Ok() : NotFound();
        }

        [HttpDelete("{id}")]
        public async Task<IActionResult> Uninstall(string id)
        {
            if (!IsLocalRequest) return OnlyOnPc();
            try { return await _plugins.UninstallAsync(id) ? Ok() : NotFound(); }
            catch (LocalizedException ex) { return BadRequest(new { error = L.Message(ex) }); }
        }

        [HttpPost("{id}/restart")]
        public IActionResult Restart(string id)
        {
            if (!IsLocalRequest) return OnlyOnPc();
            return _plugins.Restart(id) ? Ok() : NotFound();
        }

        [HttpGet("{id}/logs")]
        public IActionResult Logs(string id)
        {
            if (!IsLocalRequest) return OnlyOnPc();
            return _plugins.Logs(id) is var (lines, pluginLog) ? Ok(new { lines, pluginLog }) : NotFound();
        }

        public class ProfileRequest
        {
            /// <summary>Profiles[].Name do manifest.</summary>
            public string Name { get; set; } = "";
        }

        /// <summary>
        /// Instala um perfil que veio com o plugin, como perfis novos (ver
        /// PluginBundledProfiles). So o usuario, no PC: o plugin nao instala nada sozinho.
        /// </summary>
        [HttpPost("{id}/profiles")]
        public async Task<IActionResult> InstallProfile(string id, [FromBody] ProfileRequest request)
        {
            if (!IsDirectLocalRequest) return OnlyOnPc();
            try
            {
                var profileId = await _plugins.InstallProfileAsync(id, request.Name);
                return profileId == null ? NotFound() : Ok(new { profileId });
            }
            catch (LocalizedException ex) { return BadRequest(new { error = L.Message(ex) }); }
        }

        public class InspectorRequest
        {
            public string ButtonId { get; set; } = "";
            /// <summary>"tap", "longPress", "doubleTap" ou "active".</summary>
            public string Slot { get; set; } = "tap";
            public string Plugin { get; set; } = "";
            public string Action { get; set; } = "";
        }

        /// <summary>
        /// Abre a tela de configuracao (Property Inspector) de um botao salvo: devolve o
        /// endereco, num servidor separado, para o iframe do configurador.
        /// </summary>
        [HttpPost("inspector")]
        public async Task<IActionResult> OpenInspector([FromBody] InspectorRequest request)
        {
            if (!IsDirectLocalRequest) return OnlyOnPc();
            var port = HttpContext.Connection.LocalPort;
            try
            {
                return Ok(await _plugins.OpenInspectorAsync(request.ButtonId, request.Slot, request.Plugin,
                    request.Action, port > 0 ? port : PairingInfo.Port));
            }
            catch (PluginInspectorException ex)
            {
                return StatusCode(ex.Status, new { error = L.Message(ex) });
            }
        }

        /// <summary>200 enquanto a sessao esta aberta; 404 depois que ela acabou.</summary>
        [HttpGet("inspector/{session}")]
        public IActionResult InspectorStatus(string session)
        {
            if (!IsDirectLocalRequest) return OnlyOnPc();
            return _plugins.InspectorIsOpen(session) ? Ok() : NotFound();
        }

        [HttpDelete("inspector/{session}")]
        public IActionResult CloseInspector(string session)
        {
            if (!IsDirectLocalRequest) return OnlyOnPc();
            return _plugins.CloseInspector(session) ? Ok() : NotFound();
        }

        /// <summary>Opcoes do campo "plugin" do editor de botoes.</summary>
        [HttpGet("options/plugins")]
        public IActionResult PluginOptions() => Ok(_plugins.List()
            .Where(p => p.Actions.Any(a => a.Supported && a.Listed))
            .Select(p => new { value = p.Id, label = p.Name }));

        /// <summary>Opcoes do campo "action" do editor de botoes.</summary>
        [HttpGet("options/actions")]
        public IActionResult ActionOptions([FromQuery] string? plugin) => Ok(_plugins.List()
            .Where(p => p.Id.Equals(plugin, StringComparison.OrdinalIgnoreCase))
            .SelectMany(p => p.Actions)
            .Where(a => a.Supported && a.Listed)
            .Select(a => new { value = a.Id, label = a.Name }));

        private bool IsLocalRequest => ActionPolicy.IsLocal(HttpContext.Connection);

        // Um proxy no proprio PC tambem chega como loopback; quem repassa um pedido costuma
        // dizer de onde ele veio.
        private bool IsDirectLocalRequest => IsLocalRequest
            && !Request.Headers.ContainsKey("Forwarded") && !Request.Headers.ContainsKey("X-Forwarded-For");

        private ObjectResult OnlyOnPc() => StatusCode(StatusCodes.Status403Forbidden,
            new { error = L.T("Plugins só podem ser gerenciados no configurador do PC (http://localhost:4787).") });
    }
}
