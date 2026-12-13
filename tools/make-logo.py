"""Renders assets/logo.svg (the Bauhaus 93 d, as a path, on the pink circle; WOR-0465) to assets/logo.png,
src/Darg.Desktop/darg.png and darg.ico. Needs Inkscape and Pillow. Run from the repo root."""
import subprocess, os
from PIL import Image
INK = os.environ.get("INKSCAPE", r"D:\Program Files\Inkscape\bin\inkscape.com")
subprocess.run([INK, "assets/logo.svg", "-o", "assets/logo.png", "-w", "1024"], check=True)
big = Image.open("assets/logo.png").convert("RGBA")
big.resize((256, 256), Image.LANCZOS).save("src/Darg.Desktop/darg.png")
big.resize((256, 256), Image.LANCZOS).save("src/Darg.Desktop/darg.ico", sizes=[(s, s) for s in (16, 24, 32, 48, 64, 128, 256)])
