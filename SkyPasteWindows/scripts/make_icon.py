#!/usr/bin/env python3
"""Build the Windows PNG and ICO from the original SkyPaste artwork.

Requires Pillow: python -m pip install Pillow
"""

import math
import os
import struct
from io import BytesIO
from pathlib import Path

from PIL import Image, ImageChops, ImageDraw


WINDOWS_ROOT = Path(__file__).resolve().parents[1]
DEFAULT_SOURCE = WINDOWS_ROOT.parent / "skypaste/Assets.xcassets/AppIcon.appiconset/icon_512x512@2x.png"
ASSETS = WINDOWS_ROOT / "src/SkyPaste/Assets"
SIZES = (256, 128, 96, 64, 48, 40, 32, 24, 20, 16)


def icon_mask(side):
    """Create a smooth superellipse for the transparent corners."""
    mask = Image.new("L", (side, side))
    draw = ImageDraw.Draw(mask)
    radius = side / 2
    center = (side - 1) / 2
    power = 5
    for y in range(side):
        normalized_y = abs(y - center) / radius
        extent = radius * (1 - normalized_y**power) ** (1 / power)
        draw.line((math.ceil(center - extent), y, math.floor(center + extent), y), fill=255)

    return mask


def png_bytes(artwork, mask, size):
    dimensions = (size, size)
    image = artwork.resize(dimensions, Image.Resampling.LANCZOS)
    coverage = mask.resize(dimensions, Image.Resampling.BOX)
    image.putalpha(ImageChops.multiply(image.getchannel("A"), coverage))
    output = BytesIO()
    image.save(output, format="PNG", optimize=True)
    return output.getvalue()


def pack_ico(images):
    # ICO directory entries each point to a PNG with its own alpha channel.
    header = struct.pack("<HHH", 0, 1, len(images))
    entries = []
    offset = 6 + 16 * len(images)
    for size, png in images.items():
        dimension = 0 if size == 256 else size
        entries.append(struct.pack("<BBBBHHII", dimension, dimension, 0, 0, 1, 32, len(png), offset))
        offset += len(png)
    return header + b"".join(entries) + b"".join(images.values())


def main():
    source = Path(os.environ.get("ICON_SOURCE", DEFAULT_SOURCE))
    with Image.open(source) as image:
        if image.width != image.height:
            raise ValueError(f"Expected square icon artwork, got {image.width} × {image.height}")
        artwork = image.convert("RGBA").resize((1024, 1024), Image.Resampling.LANCZOS)

    mask = icon_mask(artwork.width)
    images = {size: png_bytes(artwork, mask, size) for size in SIZES}
    (ASSETS / "icon.png").write_bytes(images[256])
    (ASSETS / "icon.ico").write_bytes(pack_ico(images))


if __name__ == "__main__":
    main()
