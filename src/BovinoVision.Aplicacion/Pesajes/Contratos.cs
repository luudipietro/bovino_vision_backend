using BovinoVision.Dominio.Capturas;
using BovinoVision.Dominio.Pesajes;

namespace BovinoVision.Aplicacion.Pesajes;

/// <summary>El intento identifica el pedido al servicio externo: cada reintento es un trabajo nuevo.</summary>
public sealed record TrabajoInferencia(Guid IdCaptura, int Intento, string ReferenciaImagen, string TipoContenido);

/// <summary>Sin peso, <see cref="MotivoFallo"/> explica la falla y <see cref="Reintentable"/> indica si vale otro intento.</summary>
public sealed record ResultadoEstimacion(decimal? PesoKg, string VersionModelo, string? MotivoFallo = null, bool Reintentable = false);

/// <summary>Frontera del adaptador para el servicio de visión externo; las fallas de transporte se pueden reintentar.</summary>
public interface IEstimadorPeso
{
    Task<ResultadoEstimacion> EstimarAsync(TrabajoInferencia trabajo, CancellationToken cancelacion = default);
}

/// <summary>Bloqueos de fila cortos protegen las transiciones; no se mantiene ningún bloqueo mientras se estima.</summary>
public interface IColaInferencia
{
    Task<TrabajoInferencia?> ReclamarAsync(DateTimeOffset ahora, TimeSpan arrendamiento, int maximoIntentos, CancellationToken cancelacion);
    /// <summary>Cuándo hay que volver a mirar la cola: <paramref name="ahora"/> si ya hay trabajo disponible, null si está vacía.</summary>
    Task<DateTimeOffset?> ProximoVencimientoAsync(DateTimeOffset ahora, CancellationToken cancelacion);
    Task ConCapturaBloqueadaAsync(Guid id, Func<Captura, Task> accion, CancellationToken cancelacion);
    Task<Guid?> ResolverHistorialAsync(Guid idAnimal, DateTimeOffset fecha, CancellationToken cancelacion);
    void Agregar(EventoPesaje evento);
}

/// <summary>Despierta al consumidor de este mismo proceso; se llama después de confirmar la transacción que encola.</summary>
public interface IAvisoInferencia
{
    void Avisar();
}

/// <summary>
/// Patrón Options. Sección Inferencia: procesamiento en segundo plano activo, 3 intentos,
/// espera de reintento de 30 segundos, vencimiento de la concesión y del estimador de 120 segundos.
/// El consumidor no sondea la cola vacía, para que la base pueda suspenderse: lo despierta un aviso al encolar.
/// </summary>
public sealed class OpcionesInferencia
{
    public bool ProcesarEnSegundoPlano { get; set; } = true;
    public int MaximoIntentos { get; set; } = 3;
    public int DemoraReintentoSegundos { get; set; } = 30;
    public int ArrendamientoSegundos { get; set; } = 120;

    /// <summary>Espera mínima antes de volver a mirar la cola cuando hay trabajo pendiente o falló la consulta.</summary>
    public int IntervaloSegundos { get; set; } = 1;

    /// <summary>
    /// Revisión de respaldo con la cola vacía. El aviso solo llega dentro del proceso: lo que encola otra instancia
    /// sobre la misma base se ve recién en esta revisión, o antes si algo despierta al consumidor.
    /// </summary>
    public int IntervaloRespaldoMinutos { get; set; } = 60;
}
