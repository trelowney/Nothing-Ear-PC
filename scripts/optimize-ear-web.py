#!/usr/bin/env python3
"""Shrinks the product images of ear-web before they are built into the app. Needs Pillow.

Usage: optimize-ear-web.py [ear-web folder]

The app shows these images 150 pixels high, so 512 pixels are enough for a 300 % display. An image is replaced only
when the result is smaller, and a marker file keeps a second run from compressing the images again.
Idea and first version by iampaulc: https://github.com/trelowney/Nothing-Ear-PC/pull/1
"""

import io
import sys
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

from PIL import Image

MAX_SIDE = 512
QUALITY = 82


def optimize(path):
    before = path.read_bytes()
    with Image.open(io.BytesIO(before)) as image:
        if getattr(image, "is_animated", False):
            return len(before), len(before)
        image = image.convert("RGBA" if image.has_transparency_data else "RGB")
    image.thumbnail((MAX_SIDE, MAX_SIDE), Image.Resampling.LANCZOS)  # never enlarges
    after = io.BytesIO()
    image.save(after, "WEBP", quality=QUALITY)
    if after.tell() >= len(before):
        return len(before), len(before)
    path.write_bytes(after.getvalue())
    return len(before), after.tell()


def main():
    folder = Path(sys.argv[1] if len(sys.argv) > 1 else "ear-web")
    images = list((folder / "res").rglob("*.webp"))
    if not images:
        sys.exit(f"No images in {folder / 'res'}")
    marker = folder / f".optimized-{MAX_SIDE}-{QUALITY}"
    if marker.exists():
        print("The images are already optimized.")
        return
    with ThreadPoolExecutor() as pool:
        sizes = list(pool.map(optimize, images))
    marker.touch()
    before, after = (sum(column) / 2**20 for column in zip(*sizes))
    print(f"Optimized {sum(b != a for b, a in sizes)} of {len(images)} images: {before:.1f} MB -> {after:.1f} MB")


if __name__ == "__main__":
    main()
