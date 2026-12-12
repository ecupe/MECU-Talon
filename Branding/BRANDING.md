# Mecu Talon

Identidad propia de **Mecu Talon**, con **Download Manager** como subnombre, de **MECU Interactive**.

## Concepto

Tres garras geométricas en crema: dos uñas laterales curvadas hacia dentro y una garra central que se convierte en flecha de descarga. Los hombros angulosos, las puntas afiladas y las masas planas mantienen el lenguaje del estudio. La asimetría de las uñas evita una silueta de alas o una M. No se ha reutilizado ninguna parte del águila: no hay cabeza, alas ni recortes del logo original.

El SVG utiliza tres paths originales, sin imágenes incrustadas, fuentes ni dependencias. Las uñas tienen bases anchas, curvas interiores cóncavas y puntas agudas; la central continúa en la flecha de descarga. Pillow dibuja la misma geometría a 3072 × 3072 y reduce con LANCZOS. El ICO recorta los límites alfa antes de escalar y ocupa aproximadamente el 94 % del cuadro. A 16 px conserva un margen de 1 px (14/16 = 87,5 %, máximo posible con ese margen); a 16 y 32 px simplifica la garra central y engrosa su tallo.

## Archivos

| Archivo | Uso |
| --- | --- |
| `mecu-talon.ico` | Icono transparente RGBA con entradas de 16, 32, 48, 64, 128 y 256 px. |
| `logo-transparente.png` | Símbolo crema, 1024 × 1024, fondo transparente. |
| `talon-logo.svg` | Original vectorial escalable, viewBox 1024 × 1024. |
| `app-banner.png` | Cabecera de 1200 × 200: símbolo, nombre, subnombre y `by MECU Interactive`. |
| `about.png` | Imagen de 600 × 400 con símbolo, nombre, subnombre, `v1.0` y `MECU Interactive`. |
| `intro-app.mp4` | Intro del producto con el nuevo logo de garra, “Mecu Talon”, “Download Manager” y “by MECU Interactive”, sin el águila del estudio. H.264, 1920 × 1080, yuv420p, 7 s, sin audio. |
| `Theme.xaml` | ResourceDictionary autónomo WPF .NET 8, paleta y estilos de controles oscuros. Conservado sin cambios en esta actualización. |
| `fonts/Inter-*.ttf`, `fonts/OFL.txt` | Fuentes Inter estáticas y licencia SIL OFL 1.1. |
| `tools/generate_branding.py` | Generador Pillow de banner y Acerca de; SVG, logo transparente e ICO solo mediante opción explícita. |
| `tools/make_talon_intro.py` | Generador independiente de la intro con Pillow + ffmpeg. |
| `tools/intro-text.png` | Obsoleto; no se utiliza en la intro actual. |
| `tools/make_intro.ps1` | Obsoleto; sustituido por `tools/make_talon_intro.py`. |
| `tools/icon-review.png` | Comparación de tamaños del icono sobre negro y gris oscuro. |
| `tools/theme-review.png` | Controles renderizados con el tema en WPF .NET 8. |
| `tools/validation.json` | Dimensiones, modos de color, tamaños ICO y comprobación del video. |
| `tools/verify-theme/` | Verificador independiente que compila el XAML, carga sus recursos y renderiza controles en .NET 8. |

**Intro:** la identidad vigente utiliza el nuevo logo de garra con **Mecu Talon**, **Download Manager** y **by MECU Interactive**, sin el águila del estudio. Se genera con `tools/make_talon_intro.py` (Pillow + ffmpeg), de forma independiente a la actualización del banner y Acerca de.

## Paleta

| Uso | Color | Recursos WPF |
| --- | --- | --- |
| Fondo | `#0B0B0B` | `MecuBlackColor`, `MecuBlackBrush` |
| Paneles | `#151515` | `MecuPanelColor`, `MecuPanelBrush` |
| Marca, texto y progreso | `#F3EFE4` | `MecuCreamColor`, `MecuCreamBrush` |
| Texto secundario | `#8A8A8A` | `MecuGrayColor`, `MecuGrayBrush` |
| Bordes y pistas | `#3A3A3A` | `MecuDarkGrayColor`, `MecuDarkGrayBrush` |

## Nombre

- Nombre visible: **Mecu Talon** o **Mecu Talon Download Manager**, con M mayúscula y “ecu” en minúsculas. El subnombre sigue siendo **Download Manager**.
- Archivos y carpetas conservan sus nombres técnicos: **MECU-Talon**, `MECU-Talon.exe`, `mecu-talon.ico` y `%AppData%\MECU-Talon`.
- El estudio sigue siendo **MECU Interactive**, en mayúsculas; los créditos se escriben **by MECU Interactive**.
- Usar **by MECU Interactive** como firma pequeña en el banner y **MECU Interactive** en Acerca de.
- La versión se escribe exactamente **v1.0**.
- El águila de **MECU Interactive** ya no aparece en ningún entregable de **Mecu Talon**, incluida la intro.
- Mantener la proporción del símbolo y un margen libre alrededor. Usar el ICO suministrado para tamaños de Windows; no añadir detalles finos.

## Tipografía

Usar **Inter** en toda la identidad. Las fuentes incluidas en `Branding/fonts` se generaron como instancias estáticas desde la fuente variable oficial de Google Fonts. Se distribuyen bajo **SIL Open Font License 1.1**, incluida en `fonts/OFL.txt`.

| Archivo | Peso | Uso |
| --- | --- | --- |
| `fonts/Inter-Light.ttf` | 300 | “Download Manager”. |
| `fonts/Inter-Regular.ttf` | 400 | “by MECU Interactive”, “MECU Interactive” y “v1.0”. |
| `fonts/Inter-SemiBold.ttf` | 600, variante Display | “Mecu Talon”. |
| `fonts/Inter-Bold.ttf` | 700, variante Display | Énfasis en materiales que requieran negrita. |

Situar **Download Manager** debajo del nombre, aproximadamente al 40–50 % de su tamaño (26/59 px en el banner y 20/43 px en Acerca de), con espaciado moderado entre letras (2,2 px y 1,7 px respectivamente). Conservar los espacios normales del texto.

Dibujar letra por letra el subnombre con `anchor="ls"` y la misma línea base en todo el renglón; avanzar X con `font.getlength(letra) + espaciado`, sin alinear las cajas individuales de los glifos. Centrar el texto de Acerca de según su anchura total, incluido el espaciado.

La regla de Inter se aplica a la identidad vigente; `Theme.xaml` queda fuera de esta actualización y conserva su configuración anterior.

## Uso del tema

Agregar `Theme.xaml` como recurso WPF y combinarlo en `Application.Resources`:

```xml
<ResourceDictionary>
  <ResourceDictionary.MergedDictionaries>
    <ResourceDictionary Source="Branding/Theme.xaml"/>
  </ResourceDictionary.MergedDictionaries>
</ResourceDictionary>
```

Ajustar la ruta al lugar donde la aplicación incorpore el archivo. Los estilos implícitos cubren Button, TextBox, PasswordBox, CheckBox, ProgressBar, ListView, ListViewItem, GridViewColumnHeader, DataGrid, ScrollBar, ComboBox y ToolTip. También se incluyen estilos de ventana, celdas/cabeceras de DataGrid y elementos de ComboBox. Para la acción principal:

```xml
<Button Content="Download" Style="{StaticResource MecuAccentButton}"/>
```

## Regenerar y verificar

Desde la raíz del proyecto, con Python 3.13 y Pillow:

```powershell
python Branding/tools/generate_branding.py
```

Por defecto solo se regeneran y validan `app-banner.png` (1200 × 200) y `about.png` (600 × 400). Se usan exclusivamente las fuentes de `Branding/fonts`. Abrir ambas imágenes para revisar el texto, el espaciado y la alineación. No se necesita ffmpeg para estos PNG.

La regeneración adicional del SVG, el logo transparente y el ICO requiere la opción explícita siguiente; **no usarla para actualizar únicamente la tipografía o los nombres de las dos imágenes**:

```powershell
python Branding/tools/generate_branding.py --include-logo-assets
```

Con esa opción también se validan las seis entradas ICO (límites alfa y ocupación) y el SVG. El generador nunca modifica la intro ni `Theme.xaml`.

La intro tiene su propio generador; necesita Pillow y ffmpeg en PATH:

```powershell
python Branding/tools/make_talon_intro.py
```

El generador de la intro conserva el video anterior si falla ffmpeg. Revisar el video después de una regeneración. `tools/intro-text.png` y `tools/make_intro.ps1` son obsoletos y no forman parte de este flujo.

Para compilar y comprobar el tema con el SDK de .NET 8 instalado:

```powershell
Push-Location Branding/tools/verify-theme
dotnet run --project VerifyTheme.csproj -- ../../Theme.xaml
Pop-Location
```

`Theme.xaml` es el archivo fuente editable del tema; el generador de imágenes no lo sobrescribe. El verificador no usa paquetes externos. La validación realizada incluyó compilación XAML, carga del diccionario, aplicación de estilos/plantillas, proporción del indicador de progreso y revisión visual de las imágenes renderizadas.

Todos los archivos generados permanecen en `Branding`. No se modificaron `Assets`, `MECU-Talon` ni `Tests`.
