"""WOR-0465: the Darg mark with a lowercase d from many different typefaces, as full-mark SVGs (and PNGs through
Inkscape), plus a picker file (*.review.json) for Darg's own picker.

Only Google Fonts' `ofl/` folder is used: those families are SIL Open Font License, which allows a glyph in a
logo (the licence's reserved-name rule concerns selling the font, not artwork made from it). Each family's OFL.txt
is fetched with it and its first line (the copyright) is written into licences.txt so the pick can be credited.

Usage: python tools/logo-d-candidates.py <out folder> <fonts folder>
Needs: fonttools (pip), gh (signed in; reads the public google/fonts repo), Inkscape.
Every d is teal (#34c4bf) on the pink (#d74f9d) circle with the teal offset circle of assets/logo.svg."""
import base64, json, os, shutil, subprocess, sys, urllib.request
from fontTools.ttLib import TTFont
from fontTools.pens.svgPathPen import SVGPathPen
from fontTools.pens.transformPen import TransformPen
from fontTools.pens.boundsPen import BoundsPen

TEAL, PINK = "#34c4bf", "#d74f9d"
BASE = (f'<circle cx="262" cy="262" r="224" fill="{TEAL}"/>'
        f'<circle cx="238" cy="238" r="224" fill="{PINK}"/>')

# Families in google/fonts' ofl/ folder (directory names), spread across the kinds of letterform on purpose.
FAMILIES = """poppins montserrat nunito quicksand comfortaa varelaround fredoka baloo2 lexend outfit urbanist sora dmsans
manrope jost raleway josefinsans lato opensans roboto inter worksans rubik karla mulish firasans ubuntu cabin
oswald bebasneue anton archivoblack exo2 orbitron audiowide righteous bungee russoone titanone chewy bangers
luckiestguy pacifico lobster caveat shadowsintolight patrickhand indieflower gochihand architectsdaughter
specialelite pressstart2p vt323 silkscreen spacemono jetbrainsmono firacode ibmplexmono robotomono inconsolata
playfairdisplay lora merriweather librebaskerville cormorantgaramond ebgaramond crimsontext bitter zillaslab arvo
rokkitt abrilfatface alfaslabone yesevaone dmserifdisplay fraunces spectral sourceserif4 cinzel unifrakturcook
pirataone grenzegotisch almendra medievalsharp creepster fascinate monoton limelight poiretone megrim bowlbyone
passionone fugazone ultra rammettoone shrikhand lilitaone gloriahallelujah kalam handlee pangolin mali sniglet
paytoneone coiny galada sansita leaguespartan syne unbounded bricolagegrotesque spacegrotesk figtree redhatdisplay
plusjakartasans epilogue lexenddeca albertsans kumbhsans ysabeau gabarito comicneue baloobhai2 sevillana
amaticsc permanentmarker rockSalt rocksalt kaushanscript yellowtail satisfy courgette sacramento cookie
rubikmonoone rubikbubbles rubikglitch bungeeinline bungeeshade codystar gruppo jura play teko saira michroma
oxanium chakrapetch aldrich electrolize majormono display nixieone zenDots zendots tillana neucha""".split()


def gh(path):
    return json.loads(subprocess.run(["gh", "api", path], capture_output=True, text=True, check=True).stdout)


def fetch(family, fonts):
    """The family's regular-ish TTF and OFL.txt from google/fonts; None when the folder or a font isn't there."""
    try:
        items = gh(f"repos/google/fonts/contents/ofl/{family}")
    except subprocess.CalledProcessError:
        return None
    ttfs = [i for i in items if i["name"].endswith(".ttf") and "Italic" not in i["name"]]
    if not ttfs:
        return None
    pick = next((i for i in ttfs if "Regular" in i["name"]), ttfs[0])
    path = os.path.join(fonts, pick["name"].replace("[", "_").replace("]", "_").replace(",", "_"))
    if not os.path.exists(path):
        urllib.request.urlretrieve(pick["download_url"], path)
    lic = next((i for i in items if i["name"].upper().startswith("OFL")), None)
    text = urllib.request.urlopen(lic["download_url"]).read().decode("utf-8", "replace").strip().splitlines()[0] if lic else ""
    return path, text


def mark_for(font_path):
    """SVG of the whole mark with this font's d, or None when it has no d."""
    f = TTFont(font_path)
    cmap = f.getBestCmap()
    if not cmap or ord("d") not in cmap:
        return None
    gs = f.getGlyphSet()
    name = cmap[ord("d")]
    b = BoundsPen(gs)
    gs[name].draw(b)
    if b.bounds is None:
        return None
    x0, y0, x1, y1 = b.bounds
    w, h = x1 - x0, y1 - y0
    k = min(250 / h, 215 / w)  # as tall as the old d (228) or a little more, never wider than the circle allows
    # glyph space is y-up: flip, scale, put the box's middle at the circle's middle
    tx, ty = 238 - k * (x0 + x1) / 2, 238 + k * (y0 + y1) / 2
    pen = SVGPathPen(gs)
    gs[name].draw(TransformPen(pen, (k, 0, 0, -k, tx, ty)))
    return (f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 512 512" width="512" height="512">{BASE}'
            f'<path d="{pen.getCommands()}" fill="{TEAL}"/></svg>')


def main(out, fonts):
    os.makedirs(out, exist_ok=True)
    os.makedirs(fonts, exist_ok=True)
    ink = shutil.which("inkscape") or r"D:\Program Files\Inkscape\bin\inkscape.com"
    made, lic = [], []
    for fam in FAMILIES:
        got = fetch(fam.lower(), fonts)
        if not got:
            continue
        svg = mark_for(got[0])
        if not svg:
            continue
        base = f"d{len(made) + 1:02d}-{fam.lower()}"
        open(os.path.join(out, base + ".svg"), "w", encoding="utf-8").write(svg)
        subprocess.run([ink, os.path.join(out, base + ".svg"), "-o", os.path.join(out, base + ".png"), "-w", "192", "-h", "192"],
                       check=True, capture_output=True)
        made.append(base)
        lic.append(f"{base}: {os.path.basename(got[0])} | {got[1]}")
    open(os.path.join(out, "licences.txt"), "w", encoding="utf-8").write("\n".join(lic))
    json.dump({"title": "Darg logo: pick the d (WOR-0465)",
               "note": f"{len(made)} typefaces, all SIL Open Font License (Google Fonts). The file name after the number is the font. Pick one; it becomes the header mark and the app icon.",
               "folder": os.path.abspath(out),
               "rows": [{"id": "d", "note": "Pick the d you want as the mark.", "candidates": [b + ".png" for b in made]}]},
              open(os.path.join(os.path.dirname(os.path.abspath(out)), "logo-d.review.json"), "w", encoding="utf-8"), indent=2)
    print(len(made), "candidates in", out)


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
