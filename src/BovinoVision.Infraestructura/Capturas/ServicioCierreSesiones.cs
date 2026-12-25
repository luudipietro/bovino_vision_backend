using BovinoVision.Aplicacion.Capturas;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BovinoVision.Infraestructura.Capturas;

/// <summary>Finaliza periódicamente las sesiones de captura abandonadas, porque el cliente no siempre llega a cerrarlas.</summary>
internal sealed class ServicioCierreSesiones(
    IServiceScopeFactory alcances, TimeProvider tiempo, IOptions<OpcionesSesionesCaptura> opciones,
    ILogger<ServicioCierreSesiones> registro) : BackgroundService
{
    private static readonly Action<ILogger, int, Exception?> SesionesFinalizadas = LoggerMessage.Define<int>(
        LogLevel.Information, new EventId(1, "SesionesInactivasFinalizadas"), "Se finalizaron {Cantidad} sesiones de captura inactivas");

    private static readonly Action<ILogger, Exception?> ErrorCierre = LoggerMessage.Define(
        LogLevel.Error, new EventId(2, "CierreSesionesFallido"), "Error al finalizar las sesiones de captura inactivas");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            // Revisa también al arrancar: con un intervalo largo, un proceso que se reinicia seguido nunca llegaría a cerrarlas.
            try
            {
                if (opciones.Value.FinalizarInactivasEnSegundoPlano) { await FinalizarAsync(stoppingToken); }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                // Si falla, las sesiones siguen activas y se reintenta en la próxima vuelta.
                ErrorCierre(registro, error);
            }

            await Task.Delay(TimeSpan.FromMinutes(opciones.Value.IntervaloMinutos), tiempo, stoppingToken);
        }
    }

    private async Task FinalizarAsync(CancellationToken cancelacion)
    {
        await using var alcance = alcances.CreateAsyncScope();
        var cantidad = await alcance.ServiceProvider.GetRequiredService<FinalizarSesionesInactivas>().EjecutarAsync(cancelacion);
        if (cantidad > 0) { SesionesFinalizadas(registro, cantidad, null); }
    }
}
