package com.tecladomovil.app

import android.content.ContentResolver
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.net.Uri
import android.os.Build

object ImagenUtil {

    // Lado mas largo maximo de la imagen que se manda: asi el PNG no supera
    // los 16 MB que admite la cola de envio de OkHttp.
    private const val LADO_MAXIMO = 2048

    /** Lee la imagen, la reduce si hace falta y la devuelve como PNG. */
    fun comoPng(resolver: ContentResolver, uri: Uri): ByteArray {
        val bitmap = cargarReducida(resolver, uri)
        val salida = java.io.ByteArrayOutputStream()
        bitmap.compress(Bitmap.CompressFormat.PNG, 100, salida)
        bitmap.recycle()
        return salida.toByteArray()
    }

    private fun cargarReducida(resolver: ContentResolver, uri: Uri): Bitmap {
        // Android 9+: ImageDecoder reduce al decodificar y respeta la rotacion.
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            val fuente = android.graphics.ImageDecoder.createSource(resolver, uri)
            return android.graphics.ImageDecoder.decodeBitmap(fuente) { decoder, info, _ ->
                decoder.allocator = android.graphics.ImageDecoder.ALLOCATOR_SOFTWARE
                val lado = maxOf(info.size.width, info.size.height)
                if (lado > LADO_MAXIMO) {
                    val escala = LADO_MAXIMO.toFloat() / lado
                    decoder.setTargetSize(
                        maxOf(1, (info.size.width * escala).toInt()),
                        maxOf(1, (info.size.height * escala).toInt())
                    )
                }
            }
        }

        // Android 7 y 8: se decodifica con submuestreo y se rota segun EXIF.
        val medidas = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        resolver.openInputStream(uri)!!.use { BitmapFactory.decodeStream(it, null, medidas) }
        val opciones = BitmapFactory.Options().apply { inSampleSize = 1 }
        while (maxOf(medidas.outWidth, medidas.outHeight) / opciones.inSampleSize > LADO_MAXIMO) {
            opciones.inSampleSize *= 2
        }
        val bitmap = resolver.openInputStream(uri)!!.use {
            BitmapFactory.decodeStream(it, null, opciones)!!
        }
        val orientacion = resolver.openInputStream(uri)!!.use {
            android.media.ExifInterface(it).getAttributeInt(
                android.media.ExifInterface.TAG_ORIENTATION,
                android.media.ExifInterface.ORIENTATION_NORMAL
            )
        }
        val grados = when (orientacion) {
            android.media.ExifInterface.ORIENTATION_ROTATE_90 -> 90f
            android.media.ExifInterface.ORIENTATION_ROTATE_180 -> 180f
            android.media.ExifInterface.ORIENTATION_ROTATE_270 -> 270f
            else -> return bitmap
        }
        val matriz = android.graphics.Matrix().apply { postRotate(grados) }
        return Bitmap.createBitmap(bitmap, 0, 0, bitmap.width, bitmap.height, matriz, true)
    }
}
