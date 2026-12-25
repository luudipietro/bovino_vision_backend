using System.Threading.Channels;

namespace BovinoVision.Api.Tests.Infraestructura;

/// <summary>Reloj que solo avanza a pedido y publica cada espera que arma el código bajo prueba.</summary>
internal sealed class RelojManual : TimeProvider
{
    private readonly Lock _candado = new();
    private readonly List<Temporizador> _temporizadores = [];
    private readonly Channel<TimeSpan> _esperas = Channel.CreateUnbounded<TimeSpan>();
    private DateTimeOffset _ahora = new(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() { lock (_candado) { return _ahora; } }

    /// <summary>Duración de la siguiente espera armada; el límite real solo evita colgar un test que falla.</summary>
    public async Task<TimeSpan> ProximaEsperaAsync() =>
        await _esperas.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask()
            .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

    public bool HayOtraEspera => _esperas.Reader.TryPeek(out _);

    public void Avanzar(TimeSpan lapso)
    {
        Temporizador[] vencidos;
        lock (_candado)
        {
            _ahora += lapso;
            vencidos = [.. _temporizadores.Where(t => t.Vence <= _ahora)];
            _temporizadores.RemoveAll(t => t.Vence <= _ahora);
        }

        foreach (var temporizador in vencidos) { temporizador.Disparar(); }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Temporizador temporizador;
        lock (_candado)
        {
            temporizador = new Temporizador(this, () => callback(state), _ahora + dueTime);
            _temporizadores.Add(temporizador);
        }

        _esperas.Writer.TryWrite(dueTime);
        return temporizador;
    }

    private sealed class Temporizador(RelojManual reloj, Action disparar, DateTimeOffset vence) : ITimer
    {
        public DateTimeOffset Vence => vence;

        public void Disparar() => disparar();

        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose() { lock (reloj._candado) { reloj._temporizadores.Remove(this); } }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
