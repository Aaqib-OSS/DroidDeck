using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace DroidDeck.Tests
{
    /// <summary>
    /// O servidor de teste compartilhado por uma classe. Com IAsyncLifetime o xUnit o encerra
    /// sem bloquear: o Dispose sincrono segura uma das poucas threads de teste esperando um
    /// encerramento que depende delas, e numa maquina com poucos nucleos outros testes estouram
    /// o tempo. Pelo mesmo motivo, dentro de um teste e "await using", nunca "using".
    /// </summary>
    public sealed class ServerFactory : WebApplicationFactory<DroidDeck.Program>, IAsyncLifetime
    {
        public Task InitializeAsync() => Task.CompletedTask;

        Task IAsyncLifetime.DisposeAsync() => DisposeAsync().AsTask();
    }
}
