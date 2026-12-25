using BovinoVision.Api.Tests.Infraestructura;
using BovinoVision.Aplicacion.Analitica;
using BovinoVision.Aplicacion.Comun;
using BovinoVision.Aplicacion.Pesajes;
using BovinoVision.Dominio.Capturas;
using BovinoVision.Dominio.Pesajes;
using BovinoVision.Infraestructura.Pesajes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace BovinoVision.Api.Tests.Pesajes;

/// <summary>Esperas del consumidor de la cola, con un reloj manual y sin base de datos.</summary>
public sealed class ServicioInferenciaTests : IAsyncDisposable
{
    private static readonly TimeSpan Respaldo = TimeSpan.FromMinutes(60);

    private readonly RelojManual _reloj = new();
    private readonly ColaGuionada _cola = new();
    private ServiceProvider? _servicios;

    private static CancellationToken Cancelacion => TestContext.Current.CancellationToken;

    private BackgroundService Servicio => _servicios!.GetServices<IHostedService>().OfType<BackgroundService>().Single();

    private void Avisar() => _servicios!.GetRequiredService<IAvisoInferencia>().Avisar();

    private async Task IniciarAsync(params (string Clave, string Valor)[] opciones)
    {
        var configuracion = new ConfigurationBuilder()
            .AddInMemoryCollection(opciones.ToDictionary(o => $"Inferencia:{o.Clave}", o => (string?)o.Valor)).Build();
        var servicios = new ServiceCollection();
        servicios.AddLogging();
        servicios.AddSingleton<TimeProvider>(_reloj);
        servicios.AgregarInfraestructuraPesajes(configuracion);
        servicios.AddSingleton<IColaInferencia>(_cola);
        servicios.AddSingleton<IUnidadDeTrabajo>(_cola);
        servicios.AddScoped<IEvaluadorAlertas, EvaluadorAlertasNulo>();
        servicios.AddScoped<ProcesarSiguienteCaptura>();
        _servicios = servicios.BuildServiceProvider();
        await Servicio.StartAsync(Cancelacion);
    }

    public async ValueTask DisposeAsync()
    {
        if (_servicios is null) { return; }
        await Servicio.StopAsync(CancellationToken.None);
        await _servicios.DisposeAsync();
    }

    [Fact]
    public async Task Al_arrancar_drena_todo_lo_pendiente_sin_esperar_entre_capturas()
    {
        for (var i = 0; i < 3; i++) { _cola.Encolar(_reloj.GetUtcNow()); }

        await IniciarAsync();

        Assert.Equal(Respaldo, await _reloj.ProximaEsperaAsync());
        Assert.Equal(3, _cola.Procesadas);
    }

    [Fact]
    public async Task Un_aviso_procesa_la_captura_sin_que_pase_el_tiempo()
    {
        await IniciarAsync();
        await _reloj.ProximaEsperaAsync();

        _cola.Encolar(_reloj.GetUtcNow());
        Avisar();

        Assert.Equal(Respaldo, await _reloj.ProximaEsperaAsync());
        Assert.Equal(1, _cola.Procesadas);
    }

    [Fact]
    public async Task Un_aviso_que_llega_justo_antes_de_esperar_no_se_pierde()
    {
        // Se encola después de que la consulta vio la cola vacía y antes de que el consumidor empiece a esperar.
        _cola.DespuesDeConsultarVencimiento = () =>
        {
            _cola.DespuesDeConsultarVencimiento = null;
            _cola.Encolar(_reloj.GetUtcNow());
            Avisar();
        };

        await IniciarAsync();

        await _reloj.ProximaEsperaAsync();
        await _reloj.ProximaEsperaAsync();
        Assert.Equal(1, _cola.Procesadas);
    }

    [Fact]
    public async Task Con_la_cola_vacia_no_consulta_hasta_el_respaldo()
    {
        await IniciarAsync();
        await _reloj.ProximaEsperaAsync();
        var consultas = _cola.Consultas;

        _reloj.Avanzar(Respaldo - TimeSpan.FromSeconds(1));
        Assert.False(_reloj.HayOtraEspera);
        Assert.Equal(consultas, _cola.Consultas);

        // Otra instancia encoló: sin aviso, se ve en la revisión de respaldo.
        _cola.Encolar(_reloj.GetUtcNow());
        _reloj.Avanzar(TimeSpan.FromSeconds(1));
        await _reloj.ProximaEsperaAsync();
        Assert.Equal(1, _cola.Procesadas);
    }

    [Fact]
    public async Task El_respaldo_es_configurable()
    {
        await IniciarAsync((nameof(OpcionesInferencia.IntervaloRespaldoMinutos), "5"));

        Assert.Equal(TimeSpan.FromMinutes(5), await _reloj.ProximaEsperaAsync());
    }

    [Fact]
    public async Task Un_reintento_futuro_se_toma_a_su_hora_y_no_en_el_respaldo()
    {
        _cola.Encolar(_reloj.GetUtcNow().AddSeconds(30));
        await IniciarAsync();
        Assert.Equal(TimeSpan.FromSeconds(30), await _reloj.ProximaEsperaAsync());
        Assert.Equal(0, _cola.Procesadas);

        _reloj.Avanzar(TimeSpan.FromSeconds(30));

        Assert.Equal(Respaldo, await _reloj.ProximaEsperaAsync());
        Assert.Equal(1, _cola.Procesadas);
    }

    [Fact]
    public async Task El_trabajo_vencido_pero_bloqueado_se_sondea_con_el_intervalo_corto()
    {
        _cola.Encolar(_reloj.GetUtcNow());
        _cola.Bloqueada = true;
        await IniciarAsync();
        Assert.Equal(TimeSpan.FromSeconds(1), await _reloj.ProximaEsperaAsync());

        _cola.Bloqueada = false;
        _reloj.Avanzar(TimeSpan.FromSeconds(1));

        Assert.Equal(Respaldo, await _reloj.ProximaEsperaAsync());
        Assert.Equal(1, _cola.Procesadas);
    }

    [Fact]
    public async Task Los_errores_espacian_los_intentos_hasta_un_minuto_y_el_exito_los_reinicia()
    {
        _cola.Fallar = true;
        await IniciarAsync();
        foreach (var segundos in new[] { 1, 2, 4, 8, 16, 32, 60, 60 })
        {
            var espera = await _reloj.ProximaEsperaAsync();
            Assert.Equal(TimeSpan.FromSeconds(segundos), espera);
            if (segundos == 60 && _cola.Consultas == 8) { _cola.Fallar = false; }
            _reloj.Avanzar(espera);
        }

        Assert.Equal(Respaldo, await _reloj.ProximaEsperaAsync());
        _cola.Fallar = true;
        Avisar();
        Assert.Equal(TimeSpan.FromSeconds(1), await _reloj.ProximaEsperaAsync());

        // Un aviso durante la espera por error también despierta al consumidor.
        _cola.Fallar = false;
        _cola.Encolar(_reloj.GetUtcNow());
        Avisar();
        Assert.Equal(Respaldo, await _reloj.ProximaEsperaAsync());
        Assert.Equal(1, _cola.Procesadas);
    }

    [Fact]
    public async Task Desactivado_no_consulta_la_cola_ni_con_avisos()
    {
        await IniciarAsync((nameof(OpcionesInferencia.ProcesarEnSegundoPlano), "false"));
        await _reloj.ProximaEsperaAsync();

        Avisar();
        await _reloj.ProximaEsperaAsync();

        Assert.Equal(0, _cola.Consultas);
    }

    [Fact]
    public async Task Se_detiene_limpio_mientras_espera()
    {
        await IniciarAsync();
        await _reloj.ProximaEsperaAsync();

        await Servicio.StopAsync(Cancelacion).WaitAsync(TimeSpan.FromSeconds(5), Cancelacion);

        Assert.True(Servicio.ExecuteTask!.IsCompleted);
        Assert.False(Servicio.ExecuteTask.IsFaulted);
    }

    private sealed class ColaGuionada : IColaInferencia, IUnidadDeTrabajo
    {
        private readonly Lock _candado = new();
        private readonly List<DateTimeOffset> _pendientes = [];
        private int _consultas;
        private int _procesadas;

        public int Consultas => Volatile.Read(ref _consultas);
        public int Procesadas => Volatile.Read(ref _procesadas);
        public volatile bool Fallar;
        public volatile bool Bloqueada;
        public Action? DespuesDeConsultarVencimiento { get; set; }

        public void Encolar(DateTimeOffset disponible) { lock (_candado) { _pendientes.Add(disponible); } }

        public Task<TrabajoInferencia?> ReclamarAsync(DateTimeOffset ahora, TimeSpan arrendamiento, int maximoIntentos, CancellationToken cancelacion)
        {
            Interlocked.Increment(ref _consultas);
            if (Fallar) { throw new InvalidOperationException("Base no disponible"); }
            lock (_candado)
            {
                var indice = Bloqueada ? -1 : _pendientes.FindIndex(p => p <= ahora);
                if (indice < 0) { return Task.FromResult<TrabajoInferencia?>(null); }
                _pendientes.RemoveAt(indice);
                return Task.FromResult<TrabajoInferencia?>(new(Guid.CreateVersion7(), 1, "foto.jpg", "image/jpeg"));
            }
        }

        public Task<DateTimeOffset?> ProximoVencimientoAsync(DateTimeOffset ahora, CancellationToken cancelacion)
        {
            DateTimeOffset? proximo;
            lock (_candado) { proximo = _pendientes.Count == 0 ? null : _pendientes.Min(); }
            DespuesDeConsultarVencimiento?.Invoke();
            return Task.FromResult(proximo);
        }

        public Task ConCapturaBloqueadaAsync(Guid id, Func<Captura, Task> accion, CancellationToken cancelacion)
        {
            Interlocked.Increment(ref _procesadas);
            return Task.CompletedTask;
        }

        public Task<Guid?> ResolverHistorialAsync(Guid idAnimal, DateTimeOffset fecha, CancellationToken cancelacion) =>
            throw new NotSupportedException();

        public void Agregar(EventoPesaje evento) => throw new NotSupportedException();

        public Task GuardarCambiosAsync(CancellationToken cancelacion = default) => throw new NotSupportedException();
    }
}
