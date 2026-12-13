"""WOR-0465: writes alternative d shapes for the Darg mark as full-mark SVGs (and PNGs through Inkscape),
plus a picker file (*.review.json) for Darg's own picker.
Usage: python tools/logo-d-candidates.py <out folder> [--no-render]
Every d is teal (#34c4bf) on the pink (#d74f9d) circle with the teal offset shadow circle of assets/logo.svg.
A picked one is copied into assets/logo.svg and tools/make-logo.py is updated to draw it."""
import json, os, shutil, subprocess, sys

TEAL, PINK = "#34c4bf", "#d74f9d"
BASE = (f'<circle cx="262" cy="262" r="224" fill="{TEAL}"/>'
        f'<circle cx="238" cy="238" r="224" fill="{PINK}"/>')


def stroke(el, sw, cap="round", join="round"):
    return f'{el} fill="none" stroke="{TEAL}" stroke-width="{sw}" stroke-linecap="{cap}" stroke-linejoin="{join}"/>'


def ring_stem(cx, cy, r, sw, top, cap="round", bottom=None, sx=None, slant=0):
    sx = cx + r if sx is None else sx
    b = cy + r if bottom is None else bottom
    ring = stroke(f'<circle cx="{cx}" cy="{cy}" r="{r}"', sw)
    stem = stroke(f'<line x1="{sx + slant}" y1="{top}" x2="{sx}" y2="{b}"', sw, cap)
    return ring + stem


def ell_stem(cx, cy, rx, ry, sw, top, cap="round", bottom=None):
    sx = cx + rx
    b = cy + ry if bottom is None else bottom
    return (stroke(f'<ellipse cx="{cx}" cy="{cy}" rx="{rx}" ry="{ry}"', sw) +
            stroke(f'<line x1="{sx}" y1="{top}" x2="{sx}" y2="{b}"', sw, cap))


def sq_stem(cx, cy, w, h, rr, sw, top, cap="round"):
    x, y = cx - w / 2, cy - h / 2
    return (stroke(f'<rect x="{x}" y="{y}" width="{w}" height="{h}" rx="{rr}"', sw) +
            stroke(f'<line x1="{cx + w/2}" y1="{top}" x2="{cx + w/2}" y2="{cy + h/2}"', sw, cap))


def solid(cx, cy, r, counter, top, sw, cap="round"):
    """A filled disc with a pink counter hole and a stem."""
    return (f'<circle cx="{cx}" cy="{cy}" r="{r}" fill="{TEAL}"/><circle cx="{cx}" cy="{cy}" r="{counter}" fill="{PINK}"/>' +
            stroke(f'<line x1="{cx + r - sw/2}" y1="{top}" x2="{cx + r - sw/2}" y2="{cy + r}"', sw, cap))


def single(sw, d, cap="round", join="round"):
    return stroke(f'<path d="{d}"', sw, cap, join)


def slanted(inner, deg=-9, cx=238, cy=238):
    return f'<g transform="rotate({deg} {cx} {cy})">{inner}</g>'


def skew(inner, deg=-10, cy=250):
    return f'<g transform="translate({-cy * __import__("math").tan(__import__("math").radians(deg)):.1f} 0) skewX({deg})">{inner}</g>'


C = []  # (name, svg fragment)


def add(name, frag):
    C.append((name, frag))


# 1-12: ring and stem, round caps, weight and size sweep
for i, (r, sw, top) in enumerate([(60, 30, 112), (64, 36, 108), (66, 44, 104), (62, 52, 112), (74, 36, 100), (76, 46, 104),
                                  (52, 40, 118), (56, 56, 112), (70, 28, 96), (68, 60, 100), (58, 34, 130), (80, 40, 96)], 1):
    add(f"ring-stem-{i}", ring_stem(222, 252, r, sw, top))

# 13-18: flat-capped stem with ring (the current look's cousins)
for i, (r, sw, top) in enumerate([(64, 42, 110), (60, 36, 100), (70, 48, 108), (56, 44, 116), (72, 38, 92), (66, 50, 124)], 13):
    add(f"flat-{i}", ring_stem(222, 252, r, sw, top, cap="butt"))

# 19-24: stem slightly past the ring (overshoot) and square caps
for i, (r, sw, top, bot) in enumerate([(64, 40, 110, 340), (64, 40, 110, 360), (60, 36, 104, 336), (68, 44, 100, 344),
                                      (62, 38, 120, 330), (66, 46, 108, 352)], 19):
    add(f"overshoot-{i}", ring_stem(222, 252, r, sw, top, cap="square", bottom=bot - 20))

# 25-30: oval bowls
for i, (rx, ry, sw, top) in enumerate([(54, 72, 38, 108), (50, 78, 36, 104), (62, 66, 40, 110), (58, 58, 34, 112),
                                      (46, 70, 42, 100), (66, 74, 36, 106)], 25):
    add(f"oval-{i}", ell_stem(224, 254, rx, ry, sw, top))

# 31-36: rounded-square bowls
for i, (w, h, rr, sw, top) in enumerate([(120, 120, 38, 38, 108), (112, 128, 44, 36, 104), (128, 110, 30, 40, 112),
                                        (124, 124, 58, 36, 106), (116, 116, 20, 40, 110), (132, 132, 50, 34, 100)], 31):
    add(f"squarish-{i}", sq_stem(224, 252, w, h, rr, sw, top))

# 37-42: slanted / italic
for i, (deg, r, sw, top) in enumerate([(-8, 62, 38, 108), (-12, 60, 34, 104), (-6, 66, 42, 108), (8, 62, 38, 108),
                                       (-14, 58, 36, 112), (-10, 68, 40, 100)], 37):
    add(f"italic-{i}", slanted(ring_stem(222, 252, r, sw, top, slant=0), deg))

# 43-46: slanted stem only (stem leans, bowl upright)
for i, (slant, r, sw, top) in enumerate([(16, 62, 38, 108), (28, 62, 36, 106), (-14, 64, 38, 110), (22, 58, 40, 112)], 43):
    add(f"lean-stem-{i}", ring_stem(222, 252, r, sw, top, slant=slant))

# 47-52: solid disc with counter (heavy, reads at 16 px)
for i, (r, c, sw, top) in enumerate([(74, 34, 40, 108), (78, 40, 36, 104), (70, 28, 44, 112), (80, 46, 34, 100),
                                    (72, 38, 40, 118), (76, 30, 42, 106)], 47):
    add(f"solid-{i}", solid(220, 254, r, c, top, sw))

# 53-58: single-stroke handwritten d: bowl and stem as one line, with a tail
add("hand-53", single(40, "M300 112 V330 Q300 350 322 342 M300 250 A66 66 0 1 0 234 316 A66 66 0 0 0 300 250"))
add("hand-54", single(38, "M296 108 V316 Q296 346 330 336 M296 262 C296 220 262 192 226 194 C186 196 160 226 160 262 C160 300 190 326 226 326 C262 326 296 304 296 262"))
add("hand-55", single(36, "M300 110 L300 330 M300 258 C300 222 270 194 232 196 C192 198 164 228 166 264 C168 302 198 328 234 326 C270 324 300 296 300 258"))
add("hand-56", single(42, "M298 112 V300 C298 330 312 344 338 344 M298 252 C298 214 268 190 232 190 C192 190 164 220 164 256 C164 292 192 320 232 320 C270 320 298 294 298 252"))
add("hand-57", single(34, "M312 104 C306 150 304 210 304 262 C304 296 312 322 340 330 M304 262 C304 220 270 196 232 198 C192 200 166 230 168 264 C170 300 198 322 236 320 C274 318 304 296 304 262"))
add("hand-58", single(44, "M302 112 V322 M302 252 C302 214 272 190 234 190 C194 190 166 220 166 256 C166 292 194 320 234 320 C272 320 302 294 302 252", cap="butt"))

# 59-64: serif / flag / foot variants
add("flag-59", ring_stem(222, 252, 62, 38, 116) + stroke('<line x1="230" y1="108" x2="268" y2="108"', 30, "round"))
add("flag-60", ring_stem(222, 252, 62, 38, 124) + stroke('<path d="M284 112 L316 112"', 34, "butt"))
add("foot-61", ring_stem(222, 252, 62, 38, 108, bottom=312) + stroke('<line x1="284" y1="316" x2="340" y2="316"', 36, "round"))
add("foot-62", ring_stem(222, 252, 62, 36, 108, bottom=304) + stroke('<path d="M284 312 Q296 336 330 330"', 34, "round"))
add("serif-63", ring_stem(222, 252, 62, 34, 120, cap="butt") +
    f'<rect x="248" y="104" width="74" height="22" rx="4" fill="{TEAL}"/>' +
    f'<rect x="248" y="316" width="94" height="22" rx="4" fill="{TEAL}"/>')
add("flag-64", ring_stem(222, 252, 64, 40, 130) + f'<path d="M284 124 L252 156 L252 124 Z" fill="{TEAL}" stroke="{TEAL}" stroke-width="12" stroke-linejoin="round"/>')

# 65-70: open bowls (a c-shaped bowl meeting the stem)
for i, (a0, r, sw, top) in enumerate([(35, 64, 38, 110), (50, 62, 36, 108), (28, 66, 40, 106), (60, 60, 34, 110),
                                      (42, 66, 44, 104), (20, 62, 36, 112)], 65):
    import math
    cx, cy, sx = 222, 252, 222 + r
    a = math.radians(a0)
    x1, y1 = cx + r * math.cos(a), cy - r * math.sin(a)
    x2, y2 = cx + r * math.cos(a), cy + r * math.sin(a)
    add(f"open-{i}", single(sw, f"M{x1:.1f} {y1:.1f} A{r} {r} 0 1 0 {x2:.1f} {y2:.1f}") +
        stroke(f'<line x1="{sx}" y1="{top}" x2="{sx}" y2="{cy + r}"', sw))

# 71-74: bold geometric with stem centred higher / bowl bigger than stem width
add("heavy-71", ring_stem(220, 256, 70, 58, 100, cap="butt"))
add("heavy-72", ring_stem(220, 256, 66, 64, 104))
add("light-73", ring_stem(222, 250, 74, 22, 96))
add("light-74", ring_stem(222, 250, 66, 26, 112))


def write(out, render):
    os.makedirs(out, exist_ok=True)
    ink = shutil.which("inkscape") or r"D:\Program Files\Inkscape\bin\inkscape.com"
    paths = []
    for n, (name, frag) in enumerate(C, 1):
        base = f"d{n:02d}-{name}"
        svg = f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 512 512" width="512" height="512">{BASE}<g transform="translate(238 238) scale(1.3) translate(-244 -226)">{frag}</g></svg>'
        open(os.path.join(out, base + ".svg"), "w", encoding="utf-8").write(svg)
        paths.append(base)
    if render:
        for base in paths:
            subprocess.run([ink, os.path.join(out, base + ".svg"), "-o", os.path.join(out, base + ".png"), "-w", "192", "-h", "192"],
                           check=True, capture_output=True)
    rows = [{"id": "d", "note": "Pick the d you want as the mark. Each is the full mark in the pink and teal. The file name's number is the candidate's number.",
             "candidates": [b + ".png" for b in paths]}]
    json.dump({"title": "Darg logo: pick the d (WOR-0465)",
               "note": f"{len(paths)} alternative d shapes for the teal d on the pink circle. Pick one; it becomes the header mark and the app icon.",
               "folder": os.path.abspath(out), "rows": rows}, open(os.path.join(out, "logo-d.review.json"), "w", encoding="utf-8"), indent=2)
    return paths


if __name__ == "__main__":
    out = sys.argv[1]
    names = write(out, "--no-render" not in sys.argv)
    print(len(names), "candidates in", out)
