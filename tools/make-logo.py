"""Renders assets/logo.svg's mark (teal d on a pink circle) to assets/logo.png, src/Darg.Desktop/darg.png and darg.ico.
Keep the numbers in step with assets/logo.svg. Needs Pillow."""
from PIL import Image, ImageDraw
S = 8; N = 512
def mark():
    im = Image.new("RGBA", (N*S, N*S), (0,0,0,0)); d = ImageDraw.Draw(im)
    def c(cx, cy, r, f): d.ellipse([(cx-r)*S, (cy-r)*S, (cx+r)*S, (cy+r)*S], fill=f)
    teal, pink = "#34c4bf", "#d74f9d"
    c(262, 262, 224, teal); c(238, 238, 224, pink)
    c(226, 248, 85, teal); c(226, 248, 43, pink)
    d.rounded_rectangle([270*S, 110*S, 312*S, 338*S], radius=10*S, fill=teal)
    return im
big = mark()
big.resize((1024, 1024), Image.LANCZOS).save("assets/logo.png")
big.resize((256, 256), Image.LANCZOS).save("src/Darg.Desktop/darg.png")
big.resize((256, 256), Image.LANCZOS).save("src/Darg.Desktop/darg.ico", sizes=[(s, s) for s in (16, 24, 32, 48, 64, 128, 256)])
