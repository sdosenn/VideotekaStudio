#!/usr/bin/env python3
"""Build the application icon from Assets/about.png (needs Pillow).

    python3 VideotekaStudio.App/Assets/Icon/make-icon.py

128 and 256 px: the About picture's title with both stripe bands, cropped square.
16-64 px, where the title cannot be read: "VS", cut from the title's V and S, over the same bands.
Writes app.ico (Windows executable and window icon) and app-<size>.png (Linux).
"""
from pathlib import Path
from PIL import Image, ImageFilter

here = Path(__file__).resolve().parent
picture = Image.open(here.parent / 'about.png').convert('RGB')

title = picture.crop((40, 101, 441, 502))

monogram = picture.crop((0, 450, 96, 546)).copy()
monogram.paste(picture.crop((90, 160, 390, 206)).resize((96, 18), Image.LANCZOS), (0, 4))
monogram.paste(picture.crop((90, 368, 390, 432)).resize((96, 18), Image.LANCZOS), (0, 74))


def letter(box):
    """The cream glyph of one title letter, with a soft mask that leaves its background out."""
    glyph = picture.crop(box)
    mask = glyph.convert('L').point(lambda value: 255 if value > 150 else 0).filter(ImageFilter.GaussianBlur(0.6))
    return glyph, mask


for box, x in (((75, 251, 114, 298), 8), ((131, 304, 169, 351), 50)):
    glyph, mask = letter(box)
    monogram.paste(glyph, (x, 25), mask)

images = {size: (monogram if size <= 64 else title).resize((size, size), Image.LANCZOS)
          for size in (16, 24, 32, 48, 64, 128, 256)}
images[256].save(here / 'app.ico', sizes=[(size, size) for size in images],
                 append_images=[images[size] for size in images if size != 256])
for size in (32, 48, 64, 128, 256):
    images[size].save(here / f'app-{size}.png')
print('Wrote', here / 'app.ico', 'and', ', '.join(f'app-{size}.png' for size in (32, 48, 64, 128, 256)))
