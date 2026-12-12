# Historial de versiones

## v1.5.0 — 2026-12-12

- Cabeceras de Chrome, Referer y cookies independientes por descarga.
- Resolución de enlaces de fuckingfast mediante WebView2 fuera de pantalla.
- Renovación de enlaces firmados caducados o de segmentos por debajo de 3 MB/s durante 20 segundos, con un máximo de una renovación por minuto por sesión.
- Reintentos desde los bytes guardados, incluido el búfer parcial, sin cancelar los demás segmentos cuando uno falla.
- Hasta 32 conexiones por archivo en fuckingfast.
- Documentación actualizada sobre requisitos y límites de los hosts.

Requiere Windows 10/11 de 64 bits y WebView2 Evergreen. La extracción automática requiere WinRAR. No resuelve cuentas premium ni captchas manuales. El ejecutable incluye .NET.

Se mantiene el límite predeterminado de tres reintentos por segmento: si se agota por lentitud persistente, el archivo parcial y su estado quedan guardados para reanudar.

Validación: compilación sin errores ni advertencias, 13 pruebas del motor correctas y una parte real de 2.097.152.000 bytes completada con renovación de enlaces y un presupuesto de 20 reintentos en el modo de prueba.
