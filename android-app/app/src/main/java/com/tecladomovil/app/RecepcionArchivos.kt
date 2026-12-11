package com.tecladomovil.app

import android.content.Context
import android.net.Uri
import android.os.Handler
import android.os.Looper
import android.provider.DocumentsContract
import android.util.Base64
import android.webkit.MimeTypeMap
import android.widget.Toast
import org.json.JSONObject
import java.io.OutputStream

/**
 * Trae archivos de la PC al celular: la PC elige que mandar (pc_pick), aca se
 * elige la carpeta, y recien ahi llegan los archivos en partes.
 */
object RecepcionArchivos {

    private val principal = Handler(Looper.getMainLooper())

    var ocupado = false
        private set

    private var app: Context? = null
    private var servicio: ConexionService? = null
    private var elegirCarpeta: (() -> Unit)? = null
    private var carpeta: Uri? = null
    private var archivoActual: Uri? = null
    private var salida: OutputStream? = null

    @Synchronized
    fun pedir(context: Context, conexion: ConexionService, pedirCarpeta: () -> Unit) {
        app = context.applicationContext
        servicio = conexion
        elegirCarpeta = pedirCarpeta
        ocupado = true
        mandar("pc_pick")
        avisar("Elegi los archivos en la PC")
    }

    /** Resultado del selector de carpetas; null si se cerro sin elegir. */
    @Synchronized
    fun carpetaElegida(arbol: Uri?) {
        if (!ocupado) return
        if (arbol == null) {
            cancelar()
            return
        }
        carpeta = DocumentsContract.buildDocumentUriUsingTree(arbol, DocumentsContract.getTreeDocumentId(arbol))
        mandar("pc_send")
        avisar("Recibiendo...")
    }

    @Synchronized
    fun recibir(msg: JSONObject) {
        if (!ocupado) return
        val contexto = app ?: return
        try {
            when (msg.optString("type")) {
                "pc_files" -> principal.post { elegirCarpeta?.invoke() }
                "pc_cancel" -> terminar("En la PC no se eligio ningun archivo")
                "pc_file_start" -> {
                    val nombre = msg.getString("name")
                    val extension = nombre.substringAfterLast('.', "").lowercase()
                    val tipo = MimeTypeMap.getSingleton().getMimeTypeFromExtension(extension)
                        ?: "application/octet-stream"
                    val nuevo = DocumentsContract.createDocument(contexto.contentResolver, carpeta!!, tipo, nombre)!!
                    archivoActual = nuevo
                    salida = contexto.contentResolver.openOutputStream(nuevo)!!
                }
                "pc_file_chunk" -> salida!!.write(Base64.decode(msg.getString("data"), Base64.DEFAULT))
                "pc_file_end" -> {
                    salida?.close()
                    salida = null
                    archivoActual = null
                }
                "pc_done" -> terminar("Archivos guardados en el celular")
                "pc_error" -> {
                    borrarAMedias()
                    terminar("La PC no pudo enviar los archivos")
                }
            }
        } catch (_: Exception) {
            mandar("pc_abort")
            borrarAMedias()
            terminar("No se pudo guardar en esa carpeta")
        }
    }

    @Synchronized
    fun cancelar() {
        if (!ocupado) return
        mandar("pc_abort")
        borrarAMedias()
        terminar("Recepcion cancelada")
    }

    private fun borrarAMedias() {
        try {
            salida?.close()
            archivoActual?.let { DocumentsContract.deleteDocument(app!!.contentResolver, it) }
        } catch (_: Exception) {
        }
        salida = null
        archivoActual = null
    }

    private fun terminar(mensaje: String) {
        ocupado = false
        carpeta = null
        elegirCarpeta = null
        avisar(mensaje)
    }

    private fun mandar(tipo: String) {
        servicio?.enviarJson(JSONObject().put("type", tipo).toString())
    }

    private fun avisar(mensaje: String) {
        val contexto = app ?: return
        principal.post { Toast.makeText(contexto, mensaje, Toast.LENGTH_SHORT).show() }
    }
}
