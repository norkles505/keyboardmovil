using System.Text.Json;
using System.Windows.Forms;

namespace windows_agent;

/// <summary>
/// Manda archivos de la PC al celular. El celular lo pide (pc_pick), aca se
/// eligen los archivos y, cuando el celular ya eligio carpeta (pc_send), se
/// mandan en partes.
/// </summary>
internal sealed class EmisorArchivos : IDisposable
{
    private const int Parte = 48 * 1024;

    private readonly Func<string, Task> _enviar;
    private volatile int _turno;   // cambia al cancelar
    private string[] _archivos = Array.Empty<string>();

    public EmisorArchivos(Func<string, Task> enviar) => _enviar = enviar;

    public void Procesar(string tipo)
    {
        switch (tipo)
        {
            case "pc_pick":
                _archivos = Array.Empty<string>();
                ElegirArchivos(++_turno);
                break;

            case "pc_send":
                var turno = _turno;
                var archivos = _archivos;
                _ = Task.Run(() => MandarAsync(archivos, turno));
                break;

            case "pc_abort":
                _turno++;
                Console.WriteLine("[-] Se cancelo el envio al celular.");
                break;
        }
    }

    private void ElegirArchivos(int turno)
    {
        var hilo = new Thread(async () =>
        {
            string[] elegidos;
            using (var duenio = new Form
            {
                TopMost = true,
                ShowInTaskbar = false,
                Opacity = 0,
                StartPosition = FormStartPosition.CenterScreen
            })
            {
                duenio.Show();
                duenio.Activate();
                using var dialogo = new OpenFileDialog { Title = "Archivos para mandar al celular", Multiselect = true };
                elegidos = dialogo.ShowDialog(duenio) == DialogResult.OK ? dialogo.FileNames : Array.Empty<string>();
            }
            if (turno != _turno) return; // ya se habia cancelado
            _archivos = elegidos;
            try { await MandarMensaje(new { type = elegidos.Length > 0 ? "pc_files" : "pc_cancel" }); }
            catch { /* el celular ya se desconecto */ }
        });
        hilo.SetApartmentState(ApartmentState.STA);
        hilo.IsBackground = true;
        hilo.Start();
    }

    private async Task MandarAsync(string[] archivos, int turno)
    {
        try
        {
            var buffer = new byte[Parte];
            foreach (var ruta in archivos)
            {
                await using var entrada = File.OpenRead(ruta);
                var nombre = Path.GetFileName(ruta);
                if (turno != _turno) return;
                Console.WriteLine($"[+] Mandando {nombre} al celular...");
                await MandarMensaje(new { type = "pc_file_start", name = nombre, size = entrada.Length });
                int leidos;
                while ((leidos = await entrada.ReadAsync(buffer)) > 0)
                {
                    if (turno != _turno) return;
                    await MandarMensaje(new { type = "pc_file_chunk", data = Convert.ToBase64String(buffer, 0, leidos) });
                }
                await MandarMensaje(new { type = "pc_file_end" });
            }
            await MandarMensaje(new { type = "pc_done" });
            Console.WriteLine($"[+] Se mandaron {archivos.Length} archivo(s) al celular.");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[!] No se pudo mandar el archivo: {ex.Message}");
            try { await MandarMensaje(new { type = "pc_error" }); } catch { }
        }
    }

    private Task MandarMensaje(object mensaje) => _enviar(JsonSerializer.Serialize(mensaje));

    public void Dispose() => _turno++;
}
