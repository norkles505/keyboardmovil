using System.Drawing;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;
using QRCoder;

namespace windows_agent;

internal partial class Program
{
    private static VentanaPrincipal? _ventana;
    private static int _celulares;

    [STAThread]
    private static void Main(string[] args)
    {
        using var unica = new Mutex(true, "TecladoMovilAgente", out var esPrimera);
        if (!esPrimera)
        {
            MessageBox.Show("Teclado Movil ya esta abierto (mira el icono junto al reloj).", "Teclado Movil");
            return;
        }

        Application.EnableVisualStyles();
        _ventana = new VentanaPrincipal();
        Console.SetOut(new EscritorRegistro(_ventana));
        _ = Task.Run(async () =>
        {
            try { await IniciarAgenteAsync(); }
            catch (Exception ex)
            {
                Console.WriteLine($"[!] El agente se detuvo: {ex.Message}");
                _ventana.Estado("Error. Mira el registro.", false);
            }
        });

        if (!args.Contains("--minimizado")) _ventana.Show();
        Application.Run();
    }

    private static void CambiarCelulares(int cambio)
    {
        var total = Interlocked.Add(ref _celulares, cambio);
        _ventana?.Estado(total > 0 ? "Celular conectado" : "Esperando conexion", total > 0);
    }
}

internal class EscritorRegistro(VentanaPrincipal ventana) : TextWriter
{
    public override Encoding Encoding => Encoding.UTF8;
    public override void WriteLine(string? texto) => ventana.Registrar(texto ?? "");
    public override void WriteLine() { }
}

internal class VentanaPrincipal : Form
{
    private const string ClaveInicio = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string NombreInicio = "TecladoMovil";

    private readonly Color _fondo = Color.FromArgb(18, 18, 18);
    private readonly Color _texto = Color.FromArgb(234, 234, 234);
    private readonly PictureBox _qr = new() { Bounds = new(60, 55, 260, 260), SizeMode = PictureBoxSizeMode.Zoom };
    private readonly Label _estado = new() { Bounds = new(0, 12, 380, 30), TextAlign = ContentAlignment.MiddleCenter, Text = "Iniciando..." };
    private readonly Label _datos = new() { Bounds = new(0, 322, 380, 28), TextAlign = ContentAlignment.MiddleCenter };
    private readonly TextBox _registro = new() { Bounds = new(12, 390, 356, 138), Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
    private readonly NotifyIcon _bandeja = new() { Text = "Teclado Movil" };
    private bool _salir;

    public VentanaPrincipal()
    {
        SuspendLayout();
        Text = "Teclado Movil";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(380, 540);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = _fondo;
        ForeColor = _texto;
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? SystemIcons.Application;
        _estado.Font = new Font("Segoe UI", 13, FontStyle.Bold);
        _registro.BackColor = Color.FromArgb(30, 30, 30);
        _registro.ForeColor = _texto;
        _registro.Font = new Font("Consolas", 8.5f);

        var inicio = new CheckBox { Text = "Arrancar junto con Windows", Bounds = new(12, 355, 356, 28) };
        using (var clave = Registry.CurrentUser.OpenSubKey(ClaveInicio))
            inicio.Checked = clave?.GetValue(NombreInicio) is not null;
        inicio.CheckedChanged += (_, _) =>
        {
            using var clave = Registry.CurrentUser.CreateSubKey(ClaveInicio);
            if (inicio.Checked) clave.SetValue(NombreInicio, $"\"{Environment.ProcessPath}\" --minimizado");
            else clave.DeleteValue(NombreInicio, false);
        };
        Controls.AddRange(new Control[] { _estado, _qr, _datos, inicio, _registro });
        ResumeLayout(false);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Mostrar QR", null, (_, _) => Mostrar());
        menu.Items.Add("Salir", null, (_, _) => { _salir = true; _bandeja.Visible = false; Application.Exit(); });
        _bandeja.Icon = Icon;
        _bandeja.ContextMenuStrip = menu;
        _bandeja.DoubleClick += (_, _) => Mostrar();
        _bandeja.Visible = true;

        // Crea el identificador ya, para poder recibir mensajes aunque arranque oculta.
        _ = Handle;
    }

    private void Mostrar()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    // Cerrar la ventana solo la esconde; se sale desde el icono junto al reloj.
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_salir && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnFormClosing(e);
    }

    private void EnVentana(Action accion)
    {
        if (!IsDisposed) BeginInvoke(accion);
    }

    public void Registrar(string linea) => EnVentana(() =>
    {
        if (_registro.TextLength > 20000) _registro.Clear();
        _registro.AppendText(linea + Environment.NewLine);
    });

    public void Estado(string texto, bool conectado) => EnVentana(() =>
    {
        _estado.Text = texto;
        _estado.ForeColor = conectado ? Color.FromArgb(102, 187, 106) : _texto;
    });

    public void MostrarDatos(string ip, string puerto, string pin) => EnVentana(() =>
    {
        using var generador = new QRCodeGenerator();
        using var datos = generador.CreateQrCode($"tecladomovil://{ip}:{puerto}/{pin}", QRCodeGenerator.ECCLevel.M);
        using var codigo = new QRCode(datos);
        _qr.Image = codigo.GetGraphic(10, Color.Black, Color.White, true);
        _datos.Text = $"IP: {ip}   Puerto: {puerto}   PIN: {pin}";
    });
}
