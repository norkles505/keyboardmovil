package com.tecladomovil.app

import android.content.Context
import android.net.Uri
import android.os.Handler
import android.os.Looper
import android.provider.OpenableColumns
import android.util.Base64
import android.widget.Toast
import org.json.JSONObject

/**
 * Manda archivos del celular a la PC por la conexion de ConexionService.
 * Primero avisa (files_offer) y espera a que en la PC elijan la carpeta;
 * recien ahi manda cada archivo en partes, para no cargarlo entero en memoria.
 */
object EnvioArchivos {

    private const val PARTE = 48 * 1024
    // Tope de lo que se deja esperando en la cola de envio (OkHttp admite 16 MB).
    private const val COLA_MAXIMA = 2L * 1024 * 1024

    private val principal = Handler(Looper.getMainLooper())

    // Cada envio tiene su numero: cancelar es simplemente pasar a otro.
    @Volatile private var turno = 0
    @Volatile var ocupado = false
        private set
    private var servicioActual: ConexionService? = null

    fun iniciar(context: Context, servicio: ConexionService, archivos: List<Uri>) {
        val app = context.applicationContext
        if (!servicio.connected) {
            avisar(app, "No estas conectado al agente")
            return
        }
        val miTurno = ++turno
        ocupado = true
        servicioActual = servicio
        servicio.alResponderArchivos = { respuesta ->
            if (miTurno == turno) when (respuesta) {
                "files_accept" -> Thread { enviar(app, servicio, archivos, miTurno) }.start()
                "files_reject" -> terminar(app, "En la PC cancelaron el envio")
                "files_saved" -> terminar(app, "Archivos guardados en la PC")
                "files_error" -> {
                    turno++
                    terminar(app, "La PC no pudo guardar los archivos")
                }
            }
        }
        servicio.enviarJson(JSONObject().apply {
            put("type", "files_offer")
            put("count", archivos.size)
        }.toString())
        avisar(app, "Elegi en la PC donde guardar")
    }

    fun cancelar(context: Context) {
        turno++
        servicioActual?.enviarJson(JSONObject().put("type", "files_cancel").toString())
        terminar(context.applicationContext, "Envio cancelado")
    }

    private fun enviar(app: Context, servicio: ConexionService, archivos: List<Uri>, miTurno: Int) {
        try {
            avisar(app, "Enviando ${archivos.size} archivo(s)...")
            val buffer = ByteArray(PARTE)
            for (uri in archivos) {
                var nombre = "archivo"
                var tamanio = -1L
                app.contentResolver.query(uri, null, null, null, null)?.use { c ->
                    if (c.moveToFirst()) {
                        val iNombre = c.getColumnIndex(OpenableColumns.DISPLAY_NAME)
                        val iTamanio = c.getColumnIndex(OpenableColumns.SIZE)
                        if (iNombre >= 0) nombre = c.getString(iNombre) ?: nombre
                        if (iTamanio >= 0 && !c.isNull(iTamanio)) tamanio = c.getLong(iTamanio)
                    }
                }
                app.contentResolver.openInputStream(uri)!!.use { entrada ->
                    mandar(servicio, miTurno, JSONObject().put("type", "file_start")
                        .put("name", nombre).put("size", tamanio))
                    while (true) {
                        val leidos = entrada.read(buffer)
                        if (leidos < 0) break
                        mandar(servicio, miTurno, JSONObject().put("type", "file_chunk")
                            .put("data", Base64.encodeToString(buffer, 0, leidos, Base64.NO_WRAP)))
                    }
                    mandar(servicio, miTurno, JSONObject().put("type", "file_end"))
                }
            }
            // El aviso final llega cuando la PC contesta "files_saved".
            mandar(servicio, miTurno, JSONObject().put("type", "files_done"))
        } catch (_: Exception) {
            if (miTurno == turno) {
                cancelar(app)
                avisar(app, "No se pudo completar el envio")
            }
        }
    }

    private fun mandar(servicio: ConexionService, miTurno: Int, mensaje: JSONObject) {
        while (servicio.connected && miTurno == turno && servicio.colaPendiente() > COLA_MAXIMA) {
            Thread.sleep(10)
        }
        check(servicio.connected && miTurno == turno)
        servicio.enviarJson(mensaje.toString())
    }

    private fun terminar(app: Context, mensaje: String) {
        ocupado = false
        servicioActual?.alResponderArchivos = null
        avisar(app, mensaje)
    }

    private fun avisar(app: Context, mensaje: String) {
        principal.post { Toast.makeText(app, mensaje, Toast.LENGTH_SHORT).show() }
    }
}
