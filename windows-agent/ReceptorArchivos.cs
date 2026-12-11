using System.Text.Json;
using System.Windows.Forms;

namespace windows_agent;

/// <summary>
/// Recibe los archivos que manda un celular. Primero pregunta en que carpeta
/// dejarlos; despues los escribe por partes en un ".part" y al terminar cada
/// uno lo renombra, sin pisar nunca un archivo que ya exista.
/// </summary>
internal sealed class ReceptorArchivos : IDisposable
{
    private readonly Func<string, Task> _enviar;
    private int _turno;            // cambia al cancelar: descarta dialogos viejos
    private string? _carpeta;
    private FileStream? _salida;
    private string _nombre = "";
    private long _tamanio, _escritos;
    private int _siguienteAviso, _guardados, _esperados;

    public ReceptorArchivos(Func<string, Task> enviar) => _enviar = enviar;

    public void Procesar(Msg msg)
    {
        try
        {
            switch (msg.type)
            {
                case "files_offer":
                    Cancelar();
                    _esperados = msg.count ?? 1;
                    PreguntarCarpeta(_turno);
                    break;

                case "file_start" when _carpeta is not null:
                    _nombre = NombreSeguro(msg.name);
                    _tamanio = msg.size ?? -1;
                    _escritos = 0;
                    _siguienteAviso = 25;
                    _salida = new FileStream(Path.Combine(_carpeta, $"{Guid.NewGuid():N}.part"), FileMode.CreateNew);
                    Console.WriteLine($"[+] Recibiendo {_nombre}...");
                    break;

                case "file_chunk" when _salida is not null && msg.data is not null:
                    var bytes = Convert.FromBase64String(msg.data);
                    _salida.Write(bytes);
                    _escritos += bytes.Length;
                    if (_tamanio > 0 && _siguienteAviso < 100 && _escritos * 100 / _tamanio >= _siguienteAviso)
                    {
                        Console.WriteLine($"    {_nombre}: {_escritos * 100 / _tamanio}%");
                        _siguienteAviso += 25;
                    }
                    break;

                case "file_end" when _salida is not null:
                    var temporal = _salida.Name;
                    _salida.Dispose();
                    _salida = null;
                    var destino = RutaLibre(_carpeta!, _nombre);
                    File.Move(temporal, destino);
                    _guardados++;
                    Console.WriteLine($"[+] Guardado: {destino}");
                    break;

                case "files_done" when _carpeta is not null:
                    Console.WriteLine($"[+] Envio terminado: {_guardados} de {_esperados} archivo(s).");
                    Responder("files_saved");
                    _carpeta = null;
                    break;

                case "files_cancel":
                    Console.WriteLine("[-] El celular cancelo el envio de archivos.");
                    Cancelar();
                    break;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[!] No se pudo guardar el archivo: {ex.Message}");
            Cancelar();
            Responder("files_error");
        }
    }

    // El dialogo va en su propio hilo STA para no frenar la lectura de mensajes.
    private void PreguntarCarpeta(int turno)
    {
        var hilo = new Thread(() =>
        {
            using var duenio = new Form
            {
                TopMost = true,
                ShowInTaskbar = false,
                Opacity = 0,
                StartPosition = FormStartPosition.CenterScreen
            };
            duenio.Show();
            duenio.Activate();
            using var dialogo = new FolderBrowserDialog
            {
                Description = $"Donde guardar {_esperados} archivo(s) del celular",
                UseDescriptionForTitle = true
            };
            var acepto = dialogo.ShowDialog(duenio) == DialogResult.OK;
            if (turno != _turno) return; // ya se habia cancelado
            if (acepto) _carpeta = dialogo.SelectedPath;
            Responder(acepto ? "files_accept" : "files_reject");
        });
        hilo.SetApartmentState(ApartmentState.STA);
        hilo.IsBackground = true;
        hilo.Start();
    }

    private async void Responder(string tipo)
    {
        try { await _enviar(JsonSerializer.Serialize(new { type = tipo })); }
        catch { /* el celular ya se desconecto */ }
    }

    private static string NombreSeguro(string? nombre)
    {
        var limpio = Path.GetFileName(nombre ?? "");
        foreach (var c in Path.GetInvalidFileNameChars()) limpio = limpio.Replace(c, '_');
        return string.IsNullOrWhiteSpace(limpio.Trim('.')) ? "archivo" : limpio;
    }

    private static string RutaLibre(string carpeta, string nombre)
    {
        var ruta = Path.Combine(carpeta, nombre);
        for (var n = 2; File.Exists(ruta) || Directory.Exists(ruta); n++)
            ruta = Path.Combine(carpeta, $"{Path.GetFileNameWithoutExtension(nombre)} ({n}){Path.GetExtension(nombre)}");
        return ruta;
    }

    /// <summary>Olvida el envio actual y borra el archivo a medias.</summary>
    private void Cancelar()
    {
        _turno++;
        _carpeta = null;
        _guardados = 0;
        if (_salida is null) return;
        var temporal = _salida.Name;
        _salida.Dispose();
        _salida = null;
        try { File.Delete(temporal); } catch { }
    }

    public void Dispose() => Cancelar();
}
