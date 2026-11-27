using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace DroidDeck.Tests
{
    /// <summary>
    /// No localhost o configurador recebe a chave sozinho: dentro de um iframe de outro site
    /// ele funcionaria inteiro, e cliques "emprestados" criariam botoes privilegiados.
    /// </summary>
    public class FrameProtectionTests : IClassFixture<WebApplicationFactory<DroidDeck.Program>>
    {
        private readonly WebApplicationFactory<DroidDeck.Program> _factory;

        public FrameProtectionTests(WebApplicationFactory<DroidDeck.Program> factory) => _factory = factory;

        private async Task<HttpResponseMessage> Get(string url) => await _factory.CreateClient().GetAsync(url);

        [Theory]
        [InlineData("http://localhost/")]
        [InlineData("http://127.0.0.1/")]
        [InlineData("http://localhost/index.html?import=abc")]
        [InlineData("http://localhost/api/ping")]
        public async Task NoProprioPc_OutroSiteNaoPodeEnquadrar(string url)
        {
            var response = await Get(url);

            Assert.True(response.Headers.TryGetValues("Content-Security-Policy", out var policy), url);
            Assert.Contains("frame-ancestors 'self'", policy!.Single());
            Assert.Equal("SAMEORIGIN", response.Headers.GetValues("X-Frame-Options").Single());
        }

        [Fact]
        public async Task PelaRede_ContinuaPodendoSerEmbutido()
        {
            // Um painel da casa que embute o deck pelo IP do PC: ali a chave nao vem sozinha.
            var response = await Get("http://192.168.0.10/api/ping");

            Assert.False(response.Headers.Contains("X-Frame-Options"));
        }
    }
}
