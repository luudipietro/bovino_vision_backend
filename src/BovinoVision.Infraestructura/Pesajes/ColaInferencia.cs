using BovinoVision.Aplicacion.Comun;
using BovinoVision.Aplicacion.Pesajes;
using BovinoVision.Dominio.Capturas;
using BovinoVision.Dominio.Comun;
using BovinoVision.Dominio.Pesajes;
using BovinoVision.Infraestructura.Persistencia;
using Microsoft.EntityFrameworkCore;

namespace BovinoVision.Infraestructura.Pesajes;

internal sealed class ColaInferencia(BovinoVisionDbContext contexto, IUnidadDeTrabajo unidadDeTrabajo) : IColaInferencia
{
    public async Task<TrabajoInferencia?> ReclamarAsync(DateTimeOffset ahora, TimeSpan arrendamiento, int maximoIntentos, CancellationToken cancelacion)
    {
        while (true)
        {
            await using var transaccion = await contexto.Database.BeginTransactionAsync(cancelacion);
            var candidatos = await contexto.Capturas.FromSqlInterpolated($"""
                SELECT * FROM capturas
                WHERE (estado = 'pendiente' AND (proximo_intento IS NULL OR proximo_intento <= {ahora}))
                   OR (estado = 'procesando' AND vence_procesamiento <= {ahora})
                ORDER BY fecha_captura, id LIMIT 1 FOR UPDATE SKIP LOCKED
                """).ToListAsync(cancelacion);
            var captura = candidatos.SingleOrDefault();
            if (captura is null) { return null; }
            await contexto.Entry(captura).Collection(c => c.Imagenes).LoadAsync(cancelacion);

            if (captura.Estado == EstadoCaptura.Procesando)
            {
                if (captura.Intentos >= maximoIntentos)
                {
                    captura.MarcarFallida("Se agotaron los intentos de estimación tras vencer el procesamiento");
                    await unidadDeTrabajo.GuardarCambiosAsync(cancelacion);
                    await transaccion.CommitAsync(cancelacion);
                    contexto.ChangeTracker.Clear();
                    // La agotada no es trabajo, pero puede haber otra captura disponible detrás.
                    continue;
                }
                captura.ReintentarDespues("Venció el procesamiento anterior", ahora);
            }
            captura.IniciarProcesamiento(ahora.Add(arrendamiento));
            await unidadDeTrabajo.GuardarCambiosAsync(cancelacion);
            await transaccion.CommitAsync(cancelacion);
            var imagen = captura.Imagenes.OrderBy(i => i.Id).First();
            var trabajo = new TrabajoInferencia(captura.Id, captura.Intentos, imagen.ReferenciaImagen, imagen.TipoContenido);
            // Al completar hay que releer la fila después de la inferencia; la foto anterior no puede frenar a workers tardíos.
            contexto.ChangeTracker.Clear();
            return trabajo;
        }
    }

    public Task<DateTimeOffset?> ProximoVencimientoAsync(DateTimeOffset ahora, CancellationToken cancelacion) =>
        contexto.Capturas
            .Where(c => c.Estado == EstadoCaptura.Pendiente || (c.Estado == EstadoCaptura.Procesando && c.VenceProcesamiento != null))
            .MinAsync(c => c.Estado == EstadoCaptura.Pendiente ? c.ProximoIntento ?? ahora : c.VenceProcesamiento, cancelacion);

    public async Task ConCapturaBloqueadaAsync(Guid id, Func<Captura, Task> accion, CancellationToken cancelacion)
    {
        await using var transaccion = await contexto.Database.BeginTransactionAsync(cancelacion);
        var filas = await contexto.Capturas.FromSqlInterpolated($"SELECT * FROM capturas WHERE id = {id} FOR UPDATE").ToListAsync(cancelacion);
        var captura = filas.SingleOrDefault() ?? throw NoEncontradoError.De("la captura", id);
        await contexto.Entry(captura).Collection(c => c.Imagenes).LoadAsync(cancelacion);
        await accion(captura);
        // Sin cancelación: un cliente que corta durante el commit dejaría la captura encolada sin aviso al consumidor.
        await transaccion.CommitAsync(CancellationToken.None);
    }

    public async Task<Guid?> ResolverHistorialAsync(Guid idAnimal, DateTimeOffset fecha, CancellationToken cancelacion)
    {
        var animal = await contexto.Animales.Include(a => a.HistorialLotes).SingleAsync(a => a.Id == idAnimal, cancelacion);
        return animal.AsignacionEn(fecha)?.Id;
    }

    public void Agregar(EventoPesaje evento) => contexto.EventosPesaje.Add(evento);
}
