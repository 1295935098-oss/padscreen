#!/usr/bin/env python3
"""Generate the 1024x1024 PadScreen app icon.

Dependencies: Pillow + numpy (development-time only; the iOS app has none).
Run from anywhere:

    python clients/ios/tools/make_icon.py
"""

from pathlib import Path

import numpy as np
from PIL import Image, ImageChops, ImageDraw, ImageFilter

SIZE = 1024
OUTPUT = (
    Path(__file__).resolve().parents[1]
    / "PadScreen/Assets.xcassets/AppIcon.appiconset/AppIcon-1024.png"
)


def linear_gradient(width, height, start, end, diagonal=True):
    """Return an RGB gradient image between two (r, g, b) colors."""
    x = np.linspace(0.0, 1.0, width, dtype=np.float32)[None, :]
    y = np.linspace(0.0, 1.0, height, dtype=np.float32)[:, None]
    if diagonal:
        t = (x + y) / 2.0
    else:
        t = np.broadcast_to(y, (height, width))
    start = np.array(start, dtype=np.float32)
    end = np.array(end, dtype=np.float32)
    pixels = start[None, None, :] * (1.0 - t[..., None]) + end[None, None, :] * t[..., None]
    return Image.fromarray(np.clip(pixels, 0, 255).astype(np.uint8), "RGB")


def rounded_mask(box, radius):
    mask = Image.new("L", (SIZE, SIZE), 0)
    ImageDraw.Draw(mask).rounded_rectangle(box, radius=radius, fill=255)
    return mask


def composite_masked(base, layer, mask):
    """Alpha-composite layer onto base, clipped by an L mask."""
    layer = layer.copy()
    layer.putalpha(ImageChops.multiply(layer.getchannel("A"), mask))
    return Image.alpha_composite(base, layer)


def main():
    # Deep navy background with a very subtle vertical gradient.
    background = linear_gradient(SIZE, SIZE, (7, 10, 16), (14, 23, 37), diagonal=False)
    base = background.convert("RGBA")

    # Ambient cyan / blue glows behind the tablet.
    glow = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    glow_draw = ImageDraw.Draw(glow)
    glow_draw.ellipse((-260, -340, 760, 680), fill=(34, 211, 238, 72))
    glow_draw.ellipse((380, 380, 1320, 1320), fill=(37, 99, 235, 66))
    glow = glow.filter(ImageFilter.GaussianBlur(170))
    base = Image.alpha_composite(base, glow)

    # Soft shadow under the device.
    shadow = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    ImageDraw.Draw(shadow).rounded_rectangle(
        (146, 270, 878, 760), radius=88, fill=(0, 0, 0, 190)
    )
    shadow = shadow.filter(ImageFilter.GaussianBlur(44))
    base = Image.alpha_composite(base, shadow)

    # Tablet body (landscape iPad-like silhouette).
    body_box = (152, 256, 872, 744)
    ImageDraw.Draw(base).rounded_rectangle(
        body_box, radius=86, fill=(22, 31, 46, 255)
    )
    ImageDraw.Draw(base).rounded_rectangle(
        body_box, radius=86, outline=(255, 255, 255, 26), width=2
    )

    # Slightly recessed bezel.
    bezel_box = (170, 274, 854, 726)
    ImageDraw.Draw(base).rounded_rectangle(
        bezel_box, radius=72, fill=(10, 16, 26, 255)
    )

    # Gradient display.
    screen_box = (184, 288, 840, 712)
    screen = linear_gradient(SIZE, SIZE, (34, 211, 238), (59, 130, 246)).convert("RGBA")
    screen_mask = rounded_mask(screen_box, 60)
    screen_layer = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    screen_layer.paste(screen, (0, 0), screen_mask)
    base = Image.alpha_composite(base, screen_layer)

    # Deep blue shade towards the bottom of the display for depth.
    shade_pixels = np.zeros((SIZE, SIZE, 4), dtype=np.uint8)
    ys = np.linspace(0.0, 1.0, SIZE, dtype=np.float32)[:, None]
    shade_pixels[..., 3] = np.clip(ys * 96.0, 0, 255).astype(np.uint8)
    shade_pixels[..., 2] = 18
    shade = Image.fromarray(shade_pixels, "RGBA")
    base = composite_masked(base, shade, screen_mask)

    # Glass reflection.
    reflection = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    ImageDraw.Draw(reflection).polygon(
        [(184, 288), (560, 288), (318, 712), (184, 712)],
        fill=(255, 255, 255, 18),
    )
    reflection = reflection.filter(ImageFilter.GaussianBlur(3))
    base = composite_masked(base, reflection, screen_mask)

    # Screen inner outline.
    ImageDraw.Draw(base).rounded_rectangle(
        screen_box, radius=60, outline=(255, 255, 255, 52), width=2
    )

    # Home indicator.
    ImageDraw.Draw(base).rounded_rectangle(
        (466, 676, 558, 684), radius=4, fill=(255, 255, 255, 130)
    )

    # Front camera dot on the left bezel.
    ImageDraw.Draw(base).ellipse((176, 494, 184, 502), fill=(6, 12, 20, 220))

    # Touch ripple near the lower-right of the display.
    ripple = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    ripple_draw = ImageDraw.Draw(ripple)
    center = (694, 586)
    for radius, alpha, width in ((66, 42, 3), (45, 72, 3), (25, 120, 4)):
        ripple_draw.ellipse(
            (
                center[0] - radius,
                center[1] - radius,
                center[0] + radius,
                center[1] + radius,
            ),
            outline=(255, 255, 255, alpha),
            width=width,
        )
    ripple_draw.ellipse(
        (center[0] - 7, center[1] - 7, center[0] + 7, center[1] + 7),
        fill=(255, 255, 255, 210),
    )
    ripple = ripple.filter(ImageFilter.GaussianBlur(1.2))
    base = Image.alpha_composite(base, ripple)

    # Subtle vignette + film grain to avoid a flat vector look.
    yy, xx = np.mgrid[0:SIZE, 0:SIZE].astype(np.float32)
    cx = cy = SIZE / 2.0
    distance = np.sqrt((xx - cx) ** 2 + (yy - cy) ** 2) / (SIZE * 0.72)
    vignette = np.clip(1.0 - 0.28 * np.clip(distance, 0, 1) ** 2, 0.0, 1.0)
    array = np.asarray(base.convert("RGB"), dtype=np.float32) * vignette[..., None]
    noise = np.random.default_rng(2026).normal(0.0, 2.2, array.shape)
    array = np.clip(array + noise, 0, 255).astype(np.uint8)

    OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    Image.fromarray(array, "RGB").save(OUTPUT, format="PNG", optimize=True)
    print(f"wrote {OUTPUT} ({SIZE}x{SIZE})")


if __name__ == "__main__":
    main()
