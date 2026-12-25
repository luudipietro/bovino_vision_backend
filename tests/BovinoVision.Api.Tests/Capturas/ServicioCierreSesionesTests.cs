using BovinoVision.Api.Tests.Infraestructura;
using BovinoVision.Aplicacion.Capturas;
using BovinoVision.Aplicacion.Comun;
using BovinoVision.Dominio.Capturas;
using BovinoVision.Infraestructura.Capturas;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace BovinoVision.Api.Tests.Capturas;

/// <summary>Frecuencia del cierre automático, con un reloj manual y sin base de datos.</summary>
public sealed class ServicioCierreSesionesTests
{
    [Theory]
    [InlineData(null, 360)]
    [InlineData("20", 20)]
    public async Task Revisa_al_arrancar_y_despues_en_cada_intervalo_aunque_falle(string? configurado, int minutos)
    {
        var cancelacion = TestContext.Current.CancellationToken;
        var reloj = new RelojManual();
        var sesiones = new SesionesContadas { Fallar = true };
        var servicios = new ServiceCollection();
        servicios.AddLogging();
        servicios.AgregarInfraestructuraCapturas(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["SesionesCaptura:IntervaloMinutos"] = configurado }
                .Where(o => o.Value is not null)).Build());
        servicios.AddSingleton<TimeProvider>(reloj);
        servicios.AddSingleton<IRepositorioSesionesCaptura>(sesiones);
        servicios.AddSingleton<IUnidadDeTrabajo>(sesiones);
        servicios.AddScoped<FinalizarSesionesInactivas>();
        await using var proveedor = servicios.BuildServiceProvider();
        var servicio = proveedor.GetServices<IHostedService>().OfType<BackgroundService>().Single();

        await servicio.StartAsync(cancelacion);
        var espera = await reloj.ProximaEsperaAsync();
        Assert.Equal(TimeSpan.FromMinutes(minutos), espera);
        Assert.Equal(1, sesiones.Consultas);

        sesiones.Fallar = false;
        reloj.Avanzar(espera);
        await reloj.ProximaEsperaAsync();
        Assert.Equal(2, sesiones.Consultas);
        await servicio.StopAsync(cancelacion);
    }

    private sealed class SesionesContadas : IRepositorioSesionesCaptura, IUnidadDeTrabajo
    {
        private int _consultas;

        public int Consultas => Volatile.Read(ref _consultas);
        public volatile bool Fallar;

        public Task<IReadOnlyList<SesionInactiva>> ListarInactivasAsync(DateTimeOffset sinActividadDesde, CancellationToken cancelacion = default)
        {
            Interlocked.Increment(ref _consultas);
            return Fallar ? throw new InvalidOperationException("Base no disponible") : Task.FromResult<IReadOnlyList<SesionInactiva>>([]);
        }

        public Task<SesionCaptura?> ObtenerAsync(Guid id, CancellationToken cancelacion = default) => throw new NotSupportedException();

        public void Agregar(SesionCaptura sesion) => throw new NotSupportedException();

        public Task GuardarCambiosAsync(CancellationToken cancelacion = default) => throw new NotSupportedException();
    }
}
