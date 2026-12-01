"""Builds Clearloft.ico and the PNG logos from the SVG sources.

Renders each SVG with headless Microsoft Edge (transparent background), then uses Pillow
to resize and pack the Windows icon. Large sizes come from icon.svg; 16-24 px come from
icon-small.svg, which has thicker shapes that stay readable.

Usage:  python assets/icon/build_icon.py
Needs:  Microsoft Edge, Python 3.9+, Pillow
"""

from __future__ import annotations

import subprocess
import tempfile
from pathlib import Path

from PIL import Image

HERE = Path(__file__).resolve().parent
REPO = HERE.parent.parent
EDGE_CANDIDATES = [
    Path(r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"),
    Path(r"C:\Program Files\Microsoft\Edge\Application\msedge.exe"),
]
RENDER_SIZE = 1024
ICO_SIZES = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
SMALL_MAX = 24

ICO_OUT = REPO / "src" / "Clearloft.App" / "Assets" / "Clearloft.ico"
PNG_OUT = {
    HERE / "clearloft-256.png": 256,
    HERE / "clearloft-512.png": 512,
    REPO / "src" / "Clearloft.App" / "Assets" / "Clearloft.png": 64,
}


def find_edge() -> Path:
    for candidate in EDGE_CANDIDATES:
        if candidate.exists():
            return candidate
    raise SystemExit("Microsoft Edge was not found.")


def render(svg: Path, out_png: Path, edge: Path) -> Image.Image:
    html = out_png.with_suffix(".html")
    html.write_text(
        "<!doctype html><html><head><style>"
        "html,body{margin:0;padding:0;background:transparent;overflow:hidden}"
        f"img{{display:block;width:{RENDER_SIZE}px;height:{RENDER_SIZE}px}}"
        f"</style></head><body><img src='{svg.as_uri()}'></body></html>",
        encoding="utf-8",
    )
    subprocess.run(
        [
            str(edge),
            "--headless=new",
            "--disable-gpu",
            "--hide-scrollbars",
            "--default-background-color=00000000",
            f"--window-size={RENDER_SIZE},{RENDER_SIZE}",
            f"--screenshot={out_png}",
            html.as_uri(),
        ],
        check=True,
        capture_output=True,
        timeout=60,
    )
    image = Image.open(out_png).convert("RGBA")
    if image.getpixel((0, 0))[3] != 0:
        raise SystemExit(f"{out_png.name}: background is not transparent.")
    return image


def main() -> None:
    edge = find_edge()
    with tempfile.TemporaryDirectory() as tmp:
        tmp_dir = Path(tmp)
        large = render(HERE / "icon.svg", tmp_dir / "large.png", edge)
        small = render(HERE / "icon-small.svg", tmp_dir / "small.png", edge)

    frames = []
    for size in ICO_SIZES:
        source = small if size <= SMALL_MAX else large
        frames.append(source.resize((size, size), Image.LANCZOS))

    ICO_OUT.parent.mkdir(parents=True, exist_ok=True)
    biggest = frames[-1]
    biggest.save(ICO_OUT, format="ICO", sizes=[(s, s) for s in ICO_SIZES], append_images=frames[:-1])
    print(f"wrote {ICO_OUT.relative_to(REPO)}")

    for path, size in PNG_OUT.items():
        large.resize((size, size), Image.LANCZOS).save(path)
        print(f"wrote {path.relative_to(REPO)}")


if __name__ == "__main__":
    main()
