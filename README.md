# Mecu Talon Download Manager

Gestor de descargas para Windows de **MECU Interactive** (C#, .NET 8, WPF).

**[⬇ Descargar MECU-Talon.exe (v1.5)](https://github.com/ecupe/MECU-Talon/releases/latest/download/MECU-Talon.exe)**: un solo archivo, no necesita instalación. Requiere Windows 10/11 de 64 bits. Ver todas las versiones en [Releases](https://github.com/ecupe/MECU-Talon/releases).

## Requisitos

Windows 10/11 de 64 bits y el runtime WebView2 Evergreen instalado en Windows para resolver los enlaces con navegador. Para compilar desde el código fuente hace falta el SDK de .NET 8; `MECU-Talon/lib/` va versionado en el repo e incluye las DLL de WebView2 y su cargador.

## Estructura

| Carpeta / archivo | Qué es |
|---|---|
| `Assets/` | Logos y video originales del estudio (no se tocan). |
| `Branding/` | Branding de Mecu Talon: ícono, logo, banner, about y `Theme.xaml` (generados con Codex), fuente Inter (`fonts/`, licencia OFL) e intro (`tools/make_talon_intro.py`). Ver `Branding/BRANDING.md`. |
| `MECU-Talon/Themes/Glass.xaml` | Estilos "liquid glass" estilo Apple TV: tarjetas translúcidas, botones píldora, interruptores tipo iOS. Se cargan encima de `Theme.xaml`. |
| `MECU-Talon/Core/` | **Motor** (no sabe nada de la interfaz): `DownloadEngine` (segmentos HTTP Range, reintentos, reanudar), `LinkExtractor` (links desde páginas HTML), `UnrarService`, `AppSettings`, `FileNameHelper`. |
| `MECU-Talon/ViewModels/` | MVVM simple: `MainViewModel` (cola, botones, timer de 500 ms) y `DownloadItemViewModel` (cada fila). |
| `MECU-Talon/Views/` + `MainWindow.xaml` | Ventanas: intro flotante, principal (vertical, tipo teléfono), ajustes y "Acerca de". `WindowHelper` activa el vidrio de Windows 11 (Acrylic). |
| `Tests/EngineTest/` | Prueba del motor con un servidor local que soporta Range (compara SHA-256). |

## Comandos

Compilar y ejecutar en modo desarrollo:

```powershell
dotnet run --project MECU-Talon
```

Probar el motor (Range, sin Range, cortes + reintentos, estancamiento, límite de renovación, pausa/reanudar, HTML y UnRAR):

```powershell
dotnet run --project Tests/EngineTest
```

Dejar el servidor de prueba encendido para probar la app a mano (links como `http://127.0.0.1:5077/pagina`):

```powershell
dotnet run --project Tests/EngineTest -- --serve
```

Publicar el .exe único (queda en `publish\MECU-Talon.exe`):

```powershell
dotnet publish MECU-Talon/MECU-Talon.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
```

Volver a generar la intro (necesita Python con Pillow y ffmpeg):

```powershell
python Branding/tools/make_talon_intro.py
```

## Cómo funciona una descarga

1. **Sondeo**: se pide `Range: bytes=0-0`. Si el servidor responde `206`, acepta Range y dice el tamaño total.
2. Se crea `archivo.ext.mecudl` del tamaño final y se parte en N segmentos (por defecto 8).
3. Cada segmento descarga su trozo con su propia conexión y escribe directo en su posición del archivo (buffers de 1 MB).
4. El avance de cada segmento se guarda en `archivo.ext.mecudl.json` cada 2 s: si se corta, se pausa o se cierra el programa, sigue desde ahí.
5. Al terminar, `.mecudl` se renombra al nombre final y se borra el `.json`.

Si el servidor no acepta Range, se descarga con una sola conexión.

## Configuración

`%AppData%\MECU-Talon\settings.json`: carpeta de destino, conexiones por archivo, archivos a la vez, ruta de UnRAR, mostrar intro y "extraer al terminar". La contraseña del RAR no se guarda.

## Límites (a propósito)

Cada descarga usa un perfil de cabeceras de Chrome, con su Referer y sus cookies. Para los hosts compatibles, resuelve el enlace con un WebView2 fuera de pantalla que permite pasar las comprobaciones automáticas de Cloudflare y Turnstile.

Si un link firmado caduca o un segmento lleva 20 segundos por debajo de 3 MB/s, pide un enlace nuevo y reintenta desde los bytes ya guardados, como máximo una renovación por minuto por descarga. El host decide qué servidor devuelve y puede seguir aplicando límites de velocidad.

No resuelve cuentas premium ni captchas que requieran intervención manual. La resolución con navegador depende del soporte de cada host; actualmente está implementada para fuckingfast.

## Licencia

El código de Mecu Talon se distribuye bajo la [licencia MIT](LICENSE) © 2026 MECU Interactive.
La fuente Inter (`Branding/fonts/`) tiene su propia licencia, la SIL Open Font License 1.1 ([`Branding/fonts/OFL.txt`](Branding/fonts/OFL.txt)).
