"""
Genera Branding/intro-app.mp4: la intro de Mecu Talon con el NUEVO logo de garra
(sin el águila de MECU Interactive).

Línea de tiempo (7 s, 30 fps, 1920x1080, fondo #0B0B0B):
  0.3 - 1.6 s  la garra aparece con fade y un leve zoom (0.92 -> 1.0) + resplandor suave
  1.3 - 2.1 s  "Mecu Talon" sube y aparece
  1.7 - 2.5 s  "Download Manager" (más fino y espaciado)
  2.3 - 3.0 s  "by MECU Interactive" (pequeño, gris)
  2.6 - 3.6 s  un destello de luz recorre el logo (efecto vidrio)
  6.2 - 7.0 s  todo se funde a negro

Uso (desde la raíz del proyecto):
  python Branding/tools/make_talon_intro.py
Necesita Pillow y ffmpeg en el PATH.
"""
import math
import subprocess
import sys
from pathlib import Path

from PIL import Image, ImageChops, ImageDraw, ImageFilter, ImageFont

ROOT = Path(__file__).resolve().parents[2]
BRANDING = ROOT / "Branding"
OUT = BRANDING / "intro-app.mp4"
TMP = BRANDING / "tools" / "intro-render.mp4"

W, H, FPS, SECONDS = 1920, 1080, 30, 7.0
BLACK = (11, 11, 11)
CREAM = (243, 239, 228)
GRAY = (138, 138, 138)
INTER = BRANDING / "fonts"  # Inter (licencia OFL en Branding/fonts/OFL.txt)


def ease_out(x: float) -> float:
    x = min(1.0, max(0.0, x))
    return 1 - (1 - x) ** 3


def ramp(t: float, start: float, end: float) -> float:
    """0 antes de start, 1 después de end, curva suave en el medio."""
    return ease_out((t - start) / (end - start))


def text_layer(text: str, font: ImageFont.FreeTypeFont, color, tracking: float = 0) -> Image.Image:
    """Texto en una capa transparente. Con tracking, letra por letra sobre la MISMA línea base."""
    widths = [font.getlength(c) for c in text]
    total = sum(widths) + tracking * (len(text) - 1)
    ascent, descent = font.getmetrics()
    img = Image.new("RGBA", (math.ceil(total) + 4, ascent + descent + 4), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    x = 2.0
    for c, w in zip(text, widths):
        d.text((x, 2 + ascent), c, font=font, fill=color, anchor="ls")
        x += w + tracking
    return img


def with_alpha(layer: Image.Image, factor: float) -> Image.Image:
    if factor >= 1:
        return layer
    out = layer.copy()
    out.putalpha(layer.getchannel("A").point(lambda a: int(a * max(0.0, factor))))
    return out


def main() -> int:
    # --- Logo nuevo: recortar lo transparente y escalar a 400 px de alto ---
    logo = Image.open(BRANDING / "logo-transparente.png").convert("RGBA")
    logo = logo.crop(logo.getchannel("A").getbbox())
    logo_h = 400
    logo = logo.resize((round(logo.width * logo_h / logo.height), logo_h), Image.LANCZOS)
    # Un poco más oscuro que el crema puro, para que el destello de luz se note al pasar.
    r, g, b, a = logo.split()
    logo = Image.merge("RGBA", [ch.point(lambda v: int(v * 0.86)) for ch in (r, g, b)] + [a])

    # Resplandor: el mismo logo, difuminado, en crema muy suave.
    glow = Image.new("RGBA", (logo.width + 240, logo.height + 240), (0, 0, 0, 0))
    glow.paste(Image.new("RGBA", logo.size, CREAM + (255,)), (120, 120), logo)
    glow = glow.filter(ImageFilter.GaussianBlur(45))

    # --- Textos ---
    # Fuente Inter (Branding/fonts): SemiBold para el nombre, Light para el subnombre, Regular para la firma.
    title = text_layer("Mecu Talon", ImageFont.truetype(str(INTER / "Inter-SemiBold.ttf"), 108), CREAM)
    subtitle = text_layer("Download Manager", ImageFont.truetype(str(INTER / "Inter-Light.ttf"), 44), CREAM, tracking=8)
    byline = text_layer("by MECU Interactive", ImageFont.truetype(str(INTER / "Inter-Regular.ttf"), 25), GRAY, tracking=1.5)

    # --- Fondo con una luz muy tenue detrás del logo ---
    background = Image.new("RGBA", (W, H), BLACK + (255,))
    halo = Image.new("L", (W, H), 0)
    ImageDraw.Draw(halo).ellipse((W / 2 - 520, 120, W / 2 + 520, 760), fill=20)
    halo = halo.filter(ImageFilter.GaussianBlur(160))
    background = Image.composite(Image.new("RGBA", (W, H), CREAM + (255,)), background, halo)
    # Grano muy fino para que el degradado no se vea en "anillos" (banding).
    noise = Image.effect_noise((W, H), 3.0).convert("RGB")
    background = ImageChops.add(background.convert("RGB"), noise, scale=1.0, offset=-128).convert("RGBA")

    logo_cy = 400  # centro vertical del logo
    title_y, subtitle_y, byline_y = 650, 790, 950

    cmd = [
        "ffmpeg", "-y", "-loglevel", "error",
        "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", f"{W}x{H}", "-r", str(FPS), "-i", "-",
        # Perfil High nivel 4.0, sin fotogramas B y un fotograma clave por segundo:
        # así el reproductor de WPF (MediaElement) lo muestra sin congelarse.
        "-c:v", "libx264", "-preset", "slow", "-crf", "18", "-profile:v", "high", "-level:v", "4.0", "-bf", "0", "-g", "30", "-pix_fmt", "yuv420p",
        "-movflags", "+faststart", "-an", str(TMP),
    ]
    proc = subprocess.Popen(cmd, stdin=subprocess.PIPE)

    frames = int(SECONDS * FPS)
    for i in range(frames):
        t = i / FPS
        frame = background.copy()
        fade_out = 1 - ramp(t, 6.2, 7.0)

        # Logo: fade + zoom suave
        a_logo = ramp(t, 0.3, 1.6) * fade_out
        if a_logo > 0:
            scale = 0.92 + 0.08 * ramp(t, 0.3, 1.9)
            lw, lh = round(logo.width * scale), round(logo.height * scale)
            lg = logo.resize((lw, lh), Image.LANCZOS)

            # Destello: banda diagonal de luz que cruza el logo entre 2.6 y 3.6 s.
            s = (t - 2.6) / 1.0
            if 0 <= s <= 1:
                band = Image.new("L", (lw, lh), 0)
                center = -0.4 * lw + s * 1.8 * lw
                bd = ImageDraw.Draw(band)
                bd.polygon([(center - 70, 0), (center + 70, 0), (center + 70 - lh * 0.45, lh), (center - 70 - lh * 0.45, lh)], fill=150)
                band = band.filter(ImageFilter.GaussianBlur(22))
                band = ImageChops.multiply(band, lg.getchannel("A"))
                white = Image.new("RGBA", (lw, lh), (255, 255, 255, 0))
                white.putalpha(band)
                lg = Image.alpha_composite(lg, white)

            g = with_alpha(glow.resize((round(glow.width * scale), round(glow.height * scale))), 0.55 * a_logo)
            frame.alpha_composite(g, (W // 2 - g.width // 2, logo_cy - g.height // 2))
            lg = with_alpha(lg, a_logo)
            frame.alpha_composite(lg, (W // 2 - lw // 2, logo_cy - lh // 2))

        # Textos: suben 24 px mientras aparecen
        for layer, y, start in ((title, title_y, 1.3), (subtitle, subtitle_y, 1.7), (byline, byline_y, 2.3)):
            a = ramp(t, start, start + 0.8) * fade_out
            if a > 0:
                dy = round(24 * (1 - ramp(t, start, start + 0.9)))
                frame.alpha_composite(with_alpha(layer, a), (W // 2 - layer.width // 2, y + dy))

        proc.stdin.write(frame.convert("RGB").tobytes())

    proc.stdin.close()
    if proc.wait() != 0:
        print("ffmpeg falló; intro-app.mp4 no se modificó")
        return 1
    TMP.replace(OUT)
    print(f"OK: {OUT}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
