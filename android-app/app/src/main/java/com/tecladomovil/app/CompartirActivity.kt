package com.tecladomovil.app

import android.app.Activity
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.widget.Toast
import org.json.JSONObject

/**
 * Recibe lo que otra app manda con "Compartir" (una imagen, un texto o un
 * enlace) y lo pone en el portapapeles de la PC. Es invisible: envia, avisa
 * con un Toast y se cierra. Usa la conexion que ya mantiene ConexionService.
 */
class CompartirActivity : Activity() {

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        val servicio = ConexionService.activo
        if (servicio?.connected != true) {
            terminar("Abre Teclado Movil, conecta con la PC y vuelve a compartir")
            return
        }

        if (intent.type?.startsWith("image/") == true) {
            @Suppress("DEPRECATION")
            val uri: Uri? = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU)
                intent.getParcelableExtra(Intent.EXTRA_STREAM, Uri::class.java)
            else intent.getParcelableExtra(Intent.EXTRA_STREAM)

            if (uri == null) {
                terminar("No se pudo leer la imagen")
                return
            }
            // La actividad sigue abierta hasta terminar de leer: el permiso
            // sobre la imagen solo dura mientras ella exista.
            Thread {
                val mensaje = try {
                    servicio.enviarBytes(ImagenUtil.comoPng(contentResolver, uri))
                    "Imagen enviada al portapapeles de la PC"
                } catch (_: Throwable) {
                    "No se pudo enviar la imagen"
                }
                runOnUiThread { terminar(mensaje) }
            }.start()
        } else {
            val texto = intent.getCharSequenceExtra(Intent.EXTRA_TEXT)?.toString()
            if (texto.isNullOrEmpty()) {
                terminar("No hay texto para enviar")
                return
            }
            servicio.enviarJson(JSONObject().apply {
                put("type", "clipboard_text")
                put("text", texto)
            }.toString())
            terminar("Texto enviado al portapapeles de la PC")
        }
    }

    private fun terminar(mensaje: String) {
        Toast.makeText(applicationContext, mensaje, Toast.LENGTH_SHORT).show()
        finish()
    }
}
