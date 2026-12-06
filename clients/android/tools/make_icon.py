#!/usr/bin/env python3
"""生成 PadScreen Android 启动图标（各密度 mipmap PNG）。

只依赖 Pillow（本仓库的 Android 构建不依赖它；图标已生成并提交）。
在 `clients/android` 目录下运行：

    python tools/make_icon.py

输出：
    app/src/main/res/mipmap-mdpi/ic_launcher.png      (48)
    app/src/main/res/mipmap-hdpi/ic_launcher.png      (72)
    app/src/main/res/mipmap-xhdpi/ic_launcher.png     (96)
    app/src/main/res/mipmap-xxhdpi/ic_launcher.png    (144)
    app/src/main/res/mipmap-xxxhdpi/ic_launcher.png   (192)

自适应图标（API 26+）由 res/mipmap-anydpi-v26/ic_launcher.xml 与
res/drawable/ic_launcher_foreground.xml 提供，本脚本只负责 PNG 兜底。
"""

from pathlib import Path

from PIL import Image, ImageDraw

# 与 res/drawable/ic_launcher_foreground.xml 使用同一套 108x108 坐标。
VIEWPORT = 108.0

BG_TOP = (10, 16, 32, 255)
BG_BOTTOM = (6, 9, 18, 255)
CYAN = (34, 211, 238, 255)
VIOLET = (167, 139, 250, 255)
SCREEN_FILL = (34, 211, 238, 70)
SCREEN_LINE = (103, 232, 249, 200)

SIZES = {
    "mipmap-mdpi": 48,
    "mipmap-hdpi": 72,
    "mipmap-xhdpi": 96,
    "mipmap-xxhdpi": 144,
    "mipmap-xxxhdpi": 192,
}

SUPERSAMPLE = 4


def render(size: int) -> Image.Image:
    canvas = size * SUPERSAMPLE
    img = Image.new("RGBA", (canvas, canvas), (0, 0, 0, 0))

    # 背景：垂直渐变
    for y in range(canvas):
        ratio = y / max(canvas - 1, 1)
        color = tuple(
            int(BG_TOP[i] + (BG_BOTTOM[i] - BG_TOP[i]) * ratio) for i in range(4)
        )
        ImageDraw.Draw(img).line([(0, y), (canvas, y)], fill=color)

    # 圆角遮罩
    mask = Image.new("L", (canvas, canvas), 0)
    ImageDraw.Draw(mask).rounded_rectangle(
        [0, 0, canvas - 1, canvas - 1], radius=int(canvas * 0.22), fill=255
    )
    img.putalpha(mask)

    draw = ImageDraw.Draw(img)

    def px(value: float) -> float:
        return value * canvas / VIEWPORT

    def box(x0: float, y0: float, x1: float, y1: float):
        return [px(x0), px(y0), px(x1), px(y1)]

    stroke = max(2, int(3 * canvas / VIEWPORT))
    thin = max(1, int(1.5 * canvas / VIEWPORT))
    line_width = max(1, int(2.6 * canvas / VIEWPORT))

    # 显示器外框
    draw.rounded_rectangle(
        box(30, 32, 78, 68), radius=int(6 * canvas / VIEWPORT), outline=CYAN, width=stroke
    )

    # 屏幕
    draw.rounded_rectangle(
        box(35, 39, 73, 61),
        radius=int(3 * canvas / VIEWPORT),
        fill=SCREEN_FILL,
        outline=CYAN,
        width=thin,
    )

    # 屏幕内容线条
    draw.line([(px(42), px(46)), (px(58), px(46))], fill=SCREEN_LINE, width=line_width)
    draw.line([(px(42), px(53)), (px(64), px(53))], fill=SCREEN_LINE, width=line_width)

    # 支架
    draw.line([(px(54), px(68)), (px(54), px(78))], fill=VIOLET, width=stroke)
    draw.line([(px(44), px(80)), (px(64), px(80))], fill=VIOLET, width=stroke)

    return img.resize((size, size), Image.LANCZOS)


def main() -> None:
    root = Path(__file__).resolve().parent.parent
    res = root / "app" / "src" / "main" / "res"
    for folder, size in SIZES.items():
        target_dir = res / folder
        target_dir.mkdir(parents=True, exist_ok=True)
        target = target_dir / "ic_launcher.png"
        render(size).save(target, "PNG")
        print(f"wrote {target.relative_to(root)} ({size}x{size})")


if __name__ == "__main__":
    main()
