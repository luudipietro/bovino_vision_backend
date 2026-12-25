using BovinoVision.Aplicacion.Comun;

namespace BovinoVision.Aplicacion.Pesajes;

public sealed record SolicitarPesajeComando(Guid IdCaptura);

public sealed class SolicitarPesaje(IColaInferencia cola, IUnidadDeTrabajo unidadDeTrabajo, IAvisoInferencia aviso)
{
    public async Task EjecutarAsync(SolicitarPesajeComando comando, CancellationToken cancelacion = default)
    {
        await cola.ConCapturaBloqueadaAsync(comando.IdCaptura, async captura =>
        {
            captura.SolicitarEstimacion();
            await unidadDeTrabajo.GuardarCambiosAsync(cancelacion);
        }, cancelacion);
        // Recién acá la transacción está confirmada: antes, el consumidor podría despertar y no ver la captura.
        aviso.Avisar();
    }
}
