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
SIZES = (256, 128, 96, 64, 56, 48, 40, 36, 32, 28, 24, 20, 16)
SUPERSAMPLE = 8


def icon_mask(side, inset):
    """Create a smooth superellipse for the transparent corners."""
    mask = Image.new("L", (side, side))
    draw = ImageDraw.Draw(mask)
    radius = side / 2 - inset
    center = (side - 1) / 2
    power = 5
    for y in range(side):
        normalized_y = abs(y - center) / radius
        if normalized_y < 1:
            extent = radius * (1 - normalized_y**power) ** (1 / power)
            left, right = math.ceil(center - extent), math.floor(center + extent)
            if left <= right:
                draw.line((left, y, right, y), fill=255)

    return mask


def png_bytes(artwork, size):
    dimensions = (size, size)
    side = size * SUPERSAMPLE
    # Leave half a target pixel of clearance so downsampling never clips the silhouette.
    mask = icon_mask(side, SUPERSAMPLE / 2)
    image = artwork.resize((side, side), Image.Resampling.LANCZOS)
    image.putalpha(ImageChops.multiply(image.getchannel("A"), mask))
    image = image.resize(dimensions, Image.Resampling.LANCZOS)
    coverage = mask.resize(dimensions, Image.Resampling.BOX)
    # Clamp ringing outside the silhouette without applying edge coverage twice.
    image.putalpha(ImageChops.darker(image.getchannel("A"), coverage))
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
        artwork = image.convert("RGBA")

    images = {size: png_bytes(artwork, size) for size in SIZES}
    (ASSETS / "icon.png").write_bytes(images[256])
    (ASSETS / "icon.ico").write_bytes(pack_ico(images))


if __name__ == "__main__":
    main()
