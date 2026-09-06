#!/usr/bin/env python
"""Render a palette PNG from Assets/Caelix/BlockDefinitions.csv.

Rules (fixed by design, see --help for the knobs):
  * one square per CSV row that HAS an albedo colour; rows with all three
    albedo columns blank (the head/tail marker blocks) are skipped entirely.
  * duplicate colours are NOT merged - every qualifying row gets its own square.
  * squares are packed left-to-right, top-to-bottom into a near-square grid,
    CSV order preserved. Leftover cells stay background colour.
  * the image contains nothing but background + colour squares. No labels,
    no gaps, no margins.

Albedo in the CSV is authored as plain 0..1 sRGB (most values are exactly
n/255) and the generator writes it to HLSL/C# untouched, so the palette is a
straight value*255 round-trip - no gamma conversion.

Usage:
    python Tools/generate_block_palette.py
    python Tools/generate_block_palette.py --cell 32 --cols 8 --out foo.png
"""

import argparse
import csv
import math
import os
import sys

try:
    from PIL import Image
except ImportError:
    sys.exit("Pillow is required:  python -m pip install Pillow")

REPO_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DEFAULT_CSV = os.path.join(REPO_ROOT, "Assets", "Caelix", "BlockDefinitions.csv")
DEFAULT_OUT = os.path.join(REPO_ROOT, "Tools", "BlockPalette.png")

ALBEDO_COLUMNS = ("albedoR", "albedoG", "albedoB")


def parse_hex_color(text):
    """'#1a2b3c' / '1a2b3c' / '000' -> (r, g, b)."""
    s = text.lstrip("#")
    if len(s) == 3:
        s = "".join(c * 2 for c in s)
    if len(s) != 6:
        raise argparse.ArgumentTypeError("expected RRGGBB hex, got %r" % text)
    return tuple(int(s[i:i + 2], 16) for i in (0, 2, 4))


def to_byte(value):
    return max(0, min(255, int(round(value * 255.0))))


def read_colors(csv_path):
    """-> list of (name, (r, g, b)) in CSV order, colourless rows dropped."""
    colors = []
    skipped = []
    with open(csv_path, "r") as handle:
        reader = csv.DictReader(handle)
        missing = [c for c in ALBEDO_COLUMNS if c not in (reader.fieldnames or [])]
        if missing:
            sys.exit("%s has no %s column(s)" % (csv_path, ", ".join(missing)))

        for row in reader:
            name = (row.get("name") or "").strip()
            if not name:
                continue  # blank trailing line

            raw = [(row.get(c) or "").strip() for c in ALBEDO_COLUMNS]
            if not any(raw):
                skipped.append(name)  # no colour at all -> does not count
                continue

            channels = []
            for column, text in zip(ALBEDO_COLUMNS, raw):
                if not text:
                    sys.stderr.write(
                        "warning: %s has a partial albedo (%s blank), treating as 0\n"
                        % (name, column))
                    channels.append(0.0)
                else:
                    channels.append(float(text))
            colors.append((name, tuple(to_byte(v) for v in channels)))

    return colors, skipped


def build_image(colors, cell, cols, background):
    rows = int(math.ceil(len(colors) / float(cols)))
    image = Image.new("RGB", (cols * cell, rows * cell), background)
    for index, (_, rgb) in enumerate(colors):
        x = (index % cols) * cell
        y = (index // cols) * cell
        image.paste(rgb, (x, y, x + cell, y + cell))
    return image, rows


def main():
    parser = argparse.ArgumentParser(
        description="Render a packed albedo palette PNG from BlockDefinitions.csv.")
    parser.add_argument("--csv", default=DEFAULT_CSV, help="source CSV (default: %(default)s)")
    parser.add_argument("--out", default=DEFAULT_OUT, help="output PNG (default: %(default)s)")
    parser.add_argument("--cell", type=int, default=16, help="square size in px (default: 16)")
    parser.add_argument("--cols", type=int, default=0,
                        help="columns per row (default: 0 = near-square grid)")
    parser.add_argument("--bg", type=parse_hex_color, default=(0, 0, 0),
                        help="background hex colour (default: 000000)")
    parser.add_argument("--list", action="store_true",
                        help="also print each swatch's index, name and hex")
    args = parser.parse_args()

    if args.cell < 1:
        sys.exit("--cell must be >= 1")

    colors, skipped = read_colors(args.csv)
    if not colors:
        sys.exit("no coloured rows found in %s" % args.csv)

    cols = args.cols if args.cols > 0 else int(math.ceil(math.sqrt(len(colors))))
    image, rows = build_image(colors, args.cell, cols, args.bg)

    out_dir = os.path.dirname(os.path.abspath(args.out))
    if out_dir and not os.path.isdir(out_dir):
        os.makedirs(out_dir)
    image.save(args.out)

    if args.list:
        for index, (name, rgb) in enumerate(colors):
            print("%3d  (%d,%d)  #%02X%02X%02X  %s"
                  % (index, index % cols, index // cols, rgb[0], rgb[1], rgb[2], name))

    print("%s: %d swatches, %dx%d grid of %dpx cells -> %dx%d px"
          % (args.out, len(colors), cols, rows, args.cell, image.size[0], image.size[1]))
    if skipped:
        print("skipped %d colourless row(s): %s" % (len(skipped), ", ".join(skipped)))


if __name__ == "__main__" and "--annotated" not in sys.argv:
    main()


# ---------------------------------------------------------------------------
# Annotated layout (--annotated): labelled category sections, for humans.
# Categories are derived from the CSV row order / name prefix / id range.
# ---------------------------------------------------------------------------

def categorise(name, block_id, emission):
    if name.startswith("ACL_"):
        return "EMISSIVE BLOCKS"
    if name.startswith("PC"):
        return "SOLID BLOCKS"
    if block_id < 0x8000:
        return "CRYSTAL BLOCKS (transparent)"
    if name in ("CONDUCTOR", "MOTOR", "M_CORE") or name.startswith("ELEC_") or name.startswith("M_"):
        return "ELECTRONIC BLOCKS"
    return "NATURAL BLOCKS"


CATEGORY_ORDER = ["NATURAL BLOCKS", "ELECTRONIC BLOCKS", "CRYSTAL BLOCKS (transparent)",
                  "SOLID BLOCKS", "EMISSIVE BLOCKS"]


def read_rows(csv_path):
    rows = []
    with open(csv_path, "r") as handle:
        for row in csv.DictReader(handle):
            if any(not (row.get(c) or "").strip() for c in ALBEDO_COLUMNS):
                continue
            rgb = tuple(to_byte(float(row[c])) for c in ALBEDO_COLUMNS)
            rows.append((row["name"], int(row["id"], 16), rgb))
    return rows


def build_annotated(rows, cell=40, gap=6, cols=13, background=(16, 16, 20)):
    from PIL import ImageDraw, ImageFont
    try:
        font = ImageFont.truetype("segoeui.ttf", 18)
    except OSError:
        font = ImageFont.load_default()
    groups = {}
    for name, bid, rgb in rows:
        groups.setdefault(categorise(name, bid, None), []).append(rgb)
    margin, title_h, section_gap = 32, 34, 28
    width = margin * 2 + cols * (cell + gap) - gap
    height = margin
    for cat in CATEGORY_ORDER:
        n = len(groups.get(cat, []))
        if not n:
            continue
        height += title_h + math.ceil(n / cols) * (cell + gap) + section_gap
    img = Image.new("RGB", (width, height), background)
    draw = ImageDraw.Draw(img)
    y = margin
    for cat in CATEGORY_ORDER:
        colors = groups.get(cat, [])
        if not colors:
            continue
        draw.text((margin, y), cat, fill=(235, 235, 240), font=font)
        tw = draw.textlength(cat, font=font)
        draw.line((margin + tw + 12, y + 11, width - margin, y + 11), fill=(60, 60, 68), width=1)
        y += title_h
        for i, rgb in enumerate(colors):
            x = margin + (i % cols) * (cell + gap)
            yy = y + (i // cols) * (cell + gap)
            draw.rectangle((x, yy, x + cell - 1, yy + cell - 1), fill=rgb)
        y += math.ceil(len(colors) / cols) * (cell + gap) + section_gap
    return img


if __name__ == "__main__" and "--annotated" in sys.argv:
    sys.argv.remove("--annotated")
    out = os.path.join(REPO_ROOT, "Tools", "BlockPalette_Annotated.png")
    for i, a in enumerate(sys.argv):
        if a == "--out" and i + 1 < len(sys.argv):
            out = sys.argv[i + 1]
    build_annotated(read_rows(DEFAULT_CSV)).save(out)
    print("wrote", out)
    sys.exit(0)
