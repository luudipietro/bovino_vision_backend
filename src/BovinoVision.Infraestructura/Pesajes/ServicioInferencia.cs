using BovinoVision.Aplicacion.Pesajes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BovinoVision.Infraestructura.Pesajes;

/// <summary>
/// Consume la cola sin sondearla cuando está vacía: drena lo disponible y espera un aviso, el próximo vencimiento
/// persistido o la revisión de respaldo, lo que ocurra primero.
/// </summary>
internal sealed class ServicioInferencia(
    IServiceScopeFactory alcances, SenalInferencia senal, TimeProvider tiempo, IOptions<OpcionesInferencia> opciones,
    ILogger<ServicioInferencia> registro) : BackgroundService
{
    private static readonly TimeSpan EsperaMaximaPorError = TimeSpan.FromMinutes(1);

    private static readonly Action<ILogger, Exception?> ErrorProcesamiento = LoggerMessage.Define(
        LogLevel.Error, new EventId(1, "InferenciaFallida"), "Error al procesar la cola de inferencia");

    private TimeSpan EsperaMinima => TimeSpan.FromSeconds(opciones.Value.IntervaloSegundos);

    private TimeSpan EsperaRespaldo => TimeSpan.FromMinutes(opciones.Value.IntervaloRespaldoMinutos);

    // Las migraciones de arranque terminan antes de que se inicien los servicios hospedados.
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var esperaPorError = EsperaMinima;
        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan espera;
            try
            {
                espera = opciones.Value.ProcesarEnSegundoPlano ? await DrenarAsync(stoppingToken) : EsperaRespaldo;
                esperaPorError = EsperaMinima;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                // Una transacción final fallida deja la concesión persistida disponible para su recuperación.
                ErrorProcesamiento(registro, error);
                espera = esperaPorError;
                esperaPorError = Menor(esperaPorError * 2, Mayor(EsperaMinima, EsperaMaximaPorError));
            }

            await senal.EsperarAsync(espera, stoppingToken);
        }
    }

    /// <summary>Procesa todo lo disponible y devuelve cuánto se puede esperar hasta volver a mirar la cola.</summary>
    private async Task<TimeSpan> DrenarAsync(CancellationToken cancelacion)
    {
        while (true)
        {
            await using var alcance = alcances.CreateAsyncScope();
            if (await alcance.ServiceProvider.GetRequiredService<ProcesarSiguienteCaptura>().EjecutarAsync(cancelacion)) { continue; }

            var ahora = tiempo.GetUtcNow();
            var proximo = await alcance.ServiceProvider.GetRequiredService<IColaInferencia>().ProximoVencimientoAsync(ahora, cancelacion);
            // Una captura disponible que no se pudo reclamar está bloqueada por otra transacción: vale la espera mínima.
            return proximo is { } fecha ? Mayor(EsperaMinima, Menor(fecha - ahora, EsperaRespaldo)) : EsperaRespaldo;
        }
    }

    private static TimeSpan Mayor(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private static TimeSpan Menor(TimeSpan a, TimeSpan b) => a < b ? a : b;
}
