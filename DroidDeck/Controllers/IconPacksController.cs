using System.Threading.Tasks;
using DroidDeck.Lib;
using DroidDeck.Services;
using Microsoft.AspNetCore.Mvc;

namespace DroidDeck.Controllers
{
    /// <summary>
    /// Pacotes de icones instalados no PC (ver IconPackService). Como os temas, sao so dados:
    /// clientes remotos pareados tambem podem instalar e excluir.
    /// </summary>
    [ApiController]
    [Route("api/iconpacks")]
    public class IconPacksController : ControllerBase
    {
        private readonly IconPackService _packs;

        public IconPacksController(IconPackService packs) => _packs = packs;

        [HttpGet]
        public IActionResult List() => Ok(_packs.List());

        /// <summary>Instala um pacote (corpo = o arquivo). Devolve o resumo com os ignorados.</summary>
        [HttpPost]
        [RequestSizeLimit(IconPackService.MaxArchiveSize + 1)]
        public async Task<IActionResult> Import()
        {
            try
            {
                if (Request.ContentLength > IconPackService.MaxArchiveSize) throw _packs.ArchiveTooLarge();
                await using var upload = _packs.CreateUploadFile();
                var buffer = new byte[81920];
                int read;
                while ((read = await Request.Body.ReadAsync(buffer, HttpContext.RequestAborted)) > 0)
                {
                    if (upload.Length + read > IconPackService.MaxArchiveSize) throw _packs.ArchiveTooLarge();
                    await upload.WriteAsync(buffer.AsMemory(0, read), HttpContext.RequestAborted);
                }
                // Descompactar e conferir milhares de imagens leva alguns segundos.
                return Ok(await Task.Run(() => _packs.Import(upload)));
            }
            catch (LocalizedException ex) { return BadRequest(new { error = L.Message(ex) }); }
        }

        /// <summary>Uma pagina dos icones, filtrada por nome e etiquetas com ?q=.</summary>
        [HttpGet("{id}/icons")]
        public IActionResult Icons(string id, [FromQuery] string? q = null, [FromQuery] int offset = 0,
            [FromQuery] int limit = 100) =>
            _packs.Search(id, q, offset, limit) is { } page ? Ok(page) : NotFound();

        /// <summary>
        /// A imagem de um icone. Vem de um arquivo de terceiros: mesmo aberto direto no
        /// navegador, nao pode virar pagina nesta origem, rodar script nem buscar nada.
        /// </summary>
        [HttpGet("{id}/icons/{index:int}")]
        public IActionResult Icon(string id, int index)
        {
            if (_packs.Image(id, index) is not var (data, contentType)) return NotFound();
            Response.Headers.XContentTypeOptions = "nosniff";
            Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
            Response.Headers.ContentDisposition = "attachment";
            Response.Headers.CacheControl = "private, no-cache";
            return File(data, contentType);
        }

        [HttpGet("{id}/license")]
        public IActionResult License(string id)
        {
            if (_packs.License(id) is not { } text) return NotFound();
            Response.Headers.XContentTypeOptions = "nosniff";
            return Content(text, "text/plain; charset=utf-8");
        }

        [HttpDelete("{id}")]
        public IActionResult Delete(string id) => _packs.Delete(id) ? Ok() : NotFound();
    }
}
