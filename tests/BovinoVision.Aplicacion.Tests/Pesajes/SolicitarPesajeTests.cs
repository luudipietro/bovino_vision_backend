using BovinoVision.Aplicacion.Comun;
using BovinoVision.Aplicacion.Pesajes;
using BovinoVision.Dominio.Capturas;
using BovinoVision.Dominio.Comun;
using BovinoVision.Dominio.Pesajes;

namespace BovinoVision.Aplicacion.Tests.Pesajes;

public class SolicitarPesajeTests
{
    private readonly RegistroDePasos _pasos = new();
    private readonly Captura _captura = new(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), DateTimeOffset.UnixEpoch);

    private Task SolicitarAsync() =>
        new SolicitarPesaje(new ColaConPasos(_pasos, _captura), _pasos, _pasos)
            .EjecutarAsync(new SolicitarPesajeComando(_captura.Id), TestContext.Current.CancellationToken);

    [Fact]
    public async Task Avisa_al_consumidor_recien_despues_de_confirmar_la_transaccion()
    {
        _captura.AgregarImagen("foto.jpg", new string('a', 64), "image/jpeg");

        await SolicitarAsync();

        Assert.Equal(["guardar", "confirmar", "avisar"], _pasos.Pasos);
    }

    [Fact]
    public async Task No_avisa_si_la_captura_no_se_pudo_encolar()
    {
        await Assert.ThrowsAsync<OperacionInvalidaError>(SolicitarAsync);

        Assert.Empty(_pasos.Pasos);
    }

    private sealed class RegistroDePasos : IUnidadDeTrabajo, IAvisoInferencia
    {
        public List<string> Pasos { get; } = [];

        public Task GuardarCambiosAsync(CancellationToken cancelacion = default)
        {
            Pasos.Add("guardar");
            return Task.CompletedTask;
        }

        public void Avisar() => Pasos.Add("avisar");
    }

    private sealed class ColaConPasos(RegistroDePasos registro, Captura captura) : IColaInferencia
    {
        public async Task ConCapturaBloqueadaAsync(Guid id, Func<Captura, Task> accion, CancellationToken cancelacion)
        {
            await accion(captura);
            await Task.Yield();
            registro.Pasos.Add("confirmar");
        }

        public Task<TrabajoInferencia?> ReclamarAsync(DateTimeOffset ahora, TimeSpan arrendamiento, int maximoIntentos, CancellationToken cancelacion) =>
            throw new NotSupportedException();

        public Task<DateTimeOffset?> ProximoVencimientoAsync(DateTimeOffset ahora, CancellationToken cancelacion) =>
            throw new NotSupportedException();

        public Task<Guid?> ResolverHistorialAsync(Guid idAnimal, DateTimeOffset fecha, CancellationToken cancelacion) =>
            throw new NotSupportedException();

        public void Agregar(EventoPesaje evento) => throw new NotSupportedException();
    }
}
