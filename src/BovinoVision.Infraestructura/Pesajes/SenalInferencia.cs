using System.Threading.Channels;
using BovinoVision.Aplicacion.Pesajes;

namespace BovinoVision.Infraestructura.Pesajes;

/// <summary>
/// Aviso en memoria con un único lugar: varios avisos se juntan en uno y el que llega mientras el consumidor está
/// ocupado queda guardado hasta la próxima espera.
/// </summary>
internal sealed class SenalInferencia(TimeProvider tiempo) : IAvisoInferencia
{
    private readonly Channel<bool> _avisos = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    public void Avisar() => _avisos.Writer.TryWrite(true);

    /// <summary>Vuelve al recibir un aviso o al cumplirse <paramref name="maximo"/>.</summary>
    public async Task EsperarAsync(TimeSpan maximo, CancellationToken cancelacion)
    {
        using var vencimiento = new CancellationTokenSource(maximo, tiempo);
        using var limite = CancellationTokenSource.CreateLinkedTokenSource(cancelacion, vencimiento.Token);
        try
        {
            await _avisos.Reader.ReadAsync(limite.Token);
        }
        catch (OperationCanceledException) when (!cancelacion.IsCancellationRequested)
        {
            // Se cumplió la espera sin avisos.
        }
    }
}
