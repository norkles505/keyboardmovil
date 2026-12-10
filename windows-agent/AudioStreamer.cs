using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace windows_agent;

/// <summary>
/// Captura TODO el audio que esta sonando en la PC (WASAPI loopback, la
/// salida predeterminada) y lo manda al celular por el mismo WebSocket,
/// como mensajes BINARIOS de PCM 16 bits.
///
/// Formato de cada paquete: [0x01][muestras PCM16 little-endian entrelazadas].
/// El 0x01 inicial sirve para que el celular distinga el audio de los frames
/// de pantalla (un JPEG siempre empieza con 0xFF, asi que nunca se confunden).
/// Antes del primer paquete se manda un mensaje de texto
/// {"type":"audio_format","sampleRate":N,"channels":N} para que el celular
/// configure su reproductor.
///
/// Mientras esta activo, los parlantes de la PC se silencian (mute) para que
/// el sonido salga SOLO por el celular. El loopback captura el audio antes
/// del volumen/mute maestro, asi que silenciar no corta lo que se manda.
/// Al terminar (Dispose, desconexion o cierre del agente) se devuelve el
/// mute a como estaba.
/// </summary>
internal sealed class AudioStreamer : IDisposable
{
    private const byte MarcadorAudio = 0x01;

    // Cuantos AudioStreamer estan transmitiendo ahora mismo. El loop de la
    // pantalla lo consulta para bajar sus cuadros por segundo mientras hay
    // audio, y asi no competir con el audio por la red.
    private static int _activos;
    public static bool HayAudioActivo => Volatile.Read(ref _activos) > 0;

    private readonly WebSocket _socket;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _candado = new();

    // Cola chica con DropOldest: si la red se atrasa, se tiran los paquetes
    // mas viejos en vez de acumular retraso (el audio se mantiene "en vivo").
    private readonly Channel<byte[]> _cola = Channel.CreateBounded<byte[]>(
        new BoundedChannelOptions(64)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true
        });

    private MMDevice? _dispositivo;
    private WasapiLoopbackCapture? _captura;
    private int _canalesEntrada;
    private int _canalesSalida;
    private bool _esFloat;
    private bool _muteAplicado;
    private bool _liberado;
    private bool _contado;

    public AudioStreamer(WebSocket socket)
    {
        _socket = socket;
        // Si el agente se cierra con el audio activo, se devuelve el sonido a la PC.
        AppDomain.CurrentDomain.ProcessExit += AlSalirDelProceso;
    }

    private void AlSalirDelProceso(object? sender, EventArgs e) => Dispose();

    public async Task IniciarAsync()
    {
        using var enumerador = new MMDeviceEnumerator();
        _dispositivo = enumerador.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        _captura = new WasapiLoopbackCapture(_dispositivo);

        var formato = _captura.WaveFormat;
        if (formato.BitsPerSample != 32 && formato.BitsPerSample != 16)
            throw new NotSupportedException($"Formato de audio no soportado ({formato.BitsPerSample} bits).");

        _esFloat = formato.BitsPerSample == 32; // el mezclador de Windows entrega float de 32 bits
        _canalesEntrada = formato.Channels;
        _canalesSalida = Math.Min(2, formato.Channels);

        var json = JsonSerializer.Serialize(new
        {
            type = "audio_format",
            sampleRate = formato.SampleRate,
            channels = _canalesSalida
        });
        await Program.EnviarAsync(_socket, Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, _cts.Token);

        _captura.DataAvailable += AlRecibirDatos;
        _captura.RecordingStopped += (_, e) =>
        {
            if (e.Exception is not null)
                Console.WriteLine($"[!] La captura de audio se detuvo: {e.Exception.Message}");
        };

        // Se silencian los parlantes de la PC (solo si no estaban ya silenciados).
        try
        {
            var volumen = _dispositivo.AudioEndpointVolume;
            if (!volumen.Mute)
            {
                volumen.Mute = true;
                _muteAplicado = true;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[!] No se pudo silenciar la PC (el audio sonara en los dos lados): {ex.Message}");
        }

        _ = Task.Run(EnviarPaquetesAsync);
        _captura.StartRecording();
        Interlocked.Increment(ref _activos);
        _contado = true;
    }

    private void AlRecibirDatos(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded == 0 || _captura is null) return;

        var bytesPorMuestra = _captura.WaveFormat.BitsPerSample / 8;
        var frames = e.BytesRecorded / (bytesPorMuestra * _canalesEntrada);
        var paquete = new byte[1 + frames * _canalesSalida * 2];
        paquete[0] = MarcadorAudio;
        var pos = 1;

        for (var i = 0; i < frames; i++)
        {
            for (var c = 0; c < _canalesSalida; c++)
            {
                var offset = (i * _canalesEntrada + c) * bytesPorMuestra;
                short muestra;
                if (_esFloat)
                {
                    var v = BitConverter.ToSingle(e.Buffer, offset);
                    muestra = (short)(Math.Clamp(v, -1f, 1f) * 32767f);
                }
                else
                {
                    muestra = BitConverter.ToInt16(e.Buffer, offset);
                }
                paquete[pos++] = (byte)(muestra & 0xFF);
                paquete[pos++] = (byte)((muestra >> 8) & 0xFF);
            }
        }

        _cola.Writer.TryWrite(paquete);
    }

    private async Task EnviarPaquetesAsync()
    {
        try
        {
            await foreach (var paquete in _cola.Reader.ReadAllAsync(_cts.Token))
            {
                if (_socket.State != WebSocketState.Open) break;
                // Si hay atraso (varios paquetes ya esperando), se juntan hasta
                // ~40 ms de audio en un solo mensaje: menos mensajes, menos
                // trabajo para ponerse al dia. Con la red fluida no cambia nada.
                var lote = paquete;
                while (lote.Length < 8000 && _cola.Reader.TryRead(out var extra))
                {
                    var unido = new byte[lote.Length + extra.Length - 1];
                    Buffer.BlockCopy(lote, 0, unido, 0, lote.Length);
                    Buffer.BlockCopy(extra, 1, unido, lote.Length, extra.Length - 1);
                    lote = unido;
                }
                await Program.EnviarAsync(_socket, lote, WebSocketMessageType.Binary, true, _cts.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // Se corto el audio a proposito: no pasa nada.
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[!] Error mandando el audio: {ex.Message}");
        }
    }

    public void Dispose()
    {
        lock (_candado)
        {
            if (_liberado) return;
            _liberado = true;
        }

        AppDomain.CurrentDomain.ProcessExit -= AlSalirDelProceso;

        if (_contado)
        {
            Interlocked.Decrement(ref _activos);
            _contado = false;
        }

        try { _captura?.StopRecording(); } catch { }
        try { _captura?.Dispose(); } catch { }

        _cts.Cancel();
        _cola.Writer.TryComplete();

        // Se devuelve el sonido a los parlantes de la PC.
        if (_muteAplicado)
        {
            try { _dispositivo!.AudioEndpointVolume.Mute = false; } catch { }
        }

        try { _dispositivo?.Dispose(); } catch { }
        _cts.Dispose();
    }
}
