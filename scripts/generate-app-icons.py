#!/usr/bin/env python3
"""Generate CADViewer cross-platform app icons (SVG, 1024px PNG, Windows .ico, macOS .icns)."""

from __future__ import annotations

import io
import math
import os
import struct
from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter

REPO_ROOT = Path(__file__).resolve().parent.parent
ASSETS_DIR = REPO_ROOT / "src" / "CADViewer.App" / "Assets"


def lerp(a: float, b: float, t: float) -> float:
    return a + (b - a) * t


def lerp_color(c1: tuple[int, ...], c2: tuple[int, ...], t: float) -> tuple[int, ...]:
    t = max(0.0, min(1.0, t))
    return tuple(int(round(lerp(c1[i], c2[i], t))) for i in range(len(c1)))


def rounded_rect_mask(size: int, margin: int, radius: int) -> Image.Image:
    mask = Image.new("L", (size, size), 0)
    draw = ImageDraw.Draw(mask)
    draw.rounded_rectangle(
        [margin, margin, size - margin, size - margin],
        radius=radius,
        fill=255,
    )
    return mask


def fill_polygon_linear_gradient(
    base: Image.Image,
    pts: list[tuple[float, float]],
    p0: tuple[float, float],
    p1: tuple[float, float],
    c0: tuple[int, int, int, int],
    c1: tuple[int, int, int, int],
) -> None:
    """Fill a polygon with a smooth linear gradient using bounding-box compositing."""
    xs = [p[0] for p in pts]
    ys = [p[1] for p in pts]
    x0 = max(0, int(math.floor(min(xs))) - 2)
    y0 = max(0, int(math.floor(min(ys))) - 2)
    x1 = min(base.width, int(math.ceil(max(xs))) + 2)
    y1 = min(base.height, int(math.ceil(max(ys))) + 2)
    w, h = x1 - x0, y1 - y0
    if w <= 0 or h <= 0:
        return

    mask = Image.new("L", (w, h), 0)
    md = ImageDraw.Draw(mask)
    md.polygon([(x - x0, y - y0) for x, y in pts], fill=255)

    dx = p1[0] - p0[0]
    dy = p1[1] - p0[1]
    denom = dx * dx + dy * dy
    if denom < 1e-6:
        denom = 1.0

    grad = Image.new("RGBA", (w, h))
    px = grad.load()
    for yy in range(h):
        gy = y0 + yy
        wy = (gy - p0[1]) * dy
        for xx in range(w):
            gx = x0 + xx
            t = ((gx - p0[0]) * dx + wy) / denom
            px[xx, yy] = lerp_color(c0, c1, t)

    grad.putalpha(
        Image.eval(
            mask,
            lambda m: int(m * (c0[3] / 255.0)),
        )
    )
    base.alpha_composite(grad, (x0, y0))


def iso_project(x: float, y: float, z: float, cx: float, cy: float, scale: float) -> tuple[float, float]:
    """Standard isometric projection: +X down-right, +Y down-left, +Z up."""
    cos30 = math.sqrt(3.0) / 2.0
    sin30 = 0.5
    sx = cx + (x - y) * cos30 * scale
    sy = cy + (x + y) * sin30 * scale - z * scale
    return (sx, sy)


def render_icon(final_size: int = 1024) -> Image.Image:
    # 2x supersampling for crisp anti-aliased edges
    S = final_size * 2
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))

    margin = int(S * 0.065)
    radius = int(S * 0.225)
    card_mask = rounded_rect_mask(S, margin, radius)

    # 1. Soft outer drop shadow
    shadow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    sd = ImageDraw.Draw(shadow)
    sd.rounded_rectangle(
        [margin, margin + int(S * 0.018), S - margin, S - margin + int(S * 0.018)],
        radius=radius,
        fill=(4, 8, 16, 115),
    )
    shadow = shadow.filter(ImageFilter.GaussianBlur(radius=int(S * 0.022)))
    img.alpha_composite(shadow)

    # 2. Dark industrial radial gradient background inside rounded card
    bg = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    bpx = bg.load()
    cx_bg = S * 0.50
    cy_bg = S * 0.34
    max_r = S * 0.68
    c_center = (31, 45, 68, 255)   # #1F2D44
    c_mid = (18, 25, 38, 255)      # #121926
    c_edge = (11, 15, 24, 255)     # #0B0F18

    for y in range(margin, S - margin):
        dy = y - cy_bg
        dy2 = dy * dy
        for x in range(margin, S - margin):
            dx = x - cx_bg
            t = min(1.0, math.sqrt(dx * dx + dy2) / max_r)
            if t < 0.5:
                bpx[x, y] = lerp_color(c_center, c_mid, t * 2.0)
            else:
                bpx[x, y] = lerp_color(c_mid, c_edge, (t - 0.5) * 2.0)

    # Subtle isometric engineering blueprint grid on background
    grid_layer = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    gd = ImageDraw.Draw(grid_layer)
    grid_cx, grid_cy = S * 0.5, S * 0.56
    grid_scale = S * 0.085
    grid_color = (148, 163, 184, 22)
    for k in range(-6, 7):
        p_a = iso_project(k, -6, 0, grid_cx, grid_cy, grid_scale)
        p_b = iso_project(k, 6, 0, grid_cx, grid_cy, grid_scale)
        gd.line([p_a, p_b], fill=grid_color, width=max(2, S // 700))
        q_a = iso_project(-6, k, 0, grid_cx, grid_cy, grid_scale)
        q_b = iso_project(6, k, 0, grid_cx, grid_cy, grid_scale)
        gd.line([q_a, q_b], fill=grid_color, width=max(2, S // 700))
    bg.alpha_composite(grid_layer)

    # Subtle cyan/emerald ambient glow behind the CAD part
    glow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    gdraw = ImageDraw.Draw(glow)
    gdraw.ellipse(
        [S * 0.24, S * 0.20, S * 0.76, S * 0.74],
        fill=(56, 189, 248, 42),
    )
    gdraw.ellipse(
        [S * 0.36, S * 0.42, S * 0.80, S * 0.82],
        fill=(52, 211, 153, 28),
    )
    glow = glow.filter(ImageFilter.GaussianBlur(radius=int(S * 0.095)))
    bg.alpha_composite(glow)

    # Clip card
    card = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    card.paste(bg, (0, 0), card_mask)

    # Crisp rim stroke on the card
    rim = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    rd = ImageDraw.Draw(rim)
    rd.rounded_rectangle(
        [margin + 3, margin + 3, S - margin - 3, S - margin - 3],
        radius=radius - 3,
        outline=(148, 163, 184, 58),
        width=max(4, S // 340),
    )
    card.alpha_composite(rim)
    img.alpha_composite(card)

    # 3. 3D Isometric B-Rep Precision Block with True 3D Recessed Features
    cx = S * 0.50
    cy = S * 0.515
    sc = S * 0.168

    def P(x: float, y: float, z: float) -> tuple[float, float]:
        return iso_project(x, y, z, cx, cy, sc)

    # Soft ground shadow under the CAD solid
    part_shadow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    psd = ImageDraw.Draw(part_shadow)
    base_poly = [P(-1.05, -1.05, -0.92), P(1.05, -1.05, -0.92), P(1.05, 1.05, -0.92), P(-1.05, 1.05, -0.92)]
    psd.polygon(base_poly, fill=(2, 6, 14, 175))
    part_shadow = part_shadow.filter(ImageFilter.GaussianBlur(radius=int(S * 0.036)))
    img.alpha_composite(part_shadow)

    z_bot = -0.74
    z_top = 0.78

    t_bl = P(-1.0, -1.0, z_top)
    t_br = P(1.0, -1.0, z_top)
    t_fr = P(1.0, 1.0, z_top)
    t_fl = P(-1.0, 1.0, z_top)

    b_br = P(1.0, -1.0, z_bot)
    b_fr = P(1.0, 1.0, z_bot)
    b_fl = P(-1.0, 1.0, z_bot)

    # Paint Left-front face (cool deep sapphire blue)
    fill_polygon_linear_gradient(
        img,
        [t_fl, t_fr, b_fr, b_fl],
        t_fl,
        b_fr,
        (34, 134, 232, 255),   # #2286E8
        (16, 56, 130, 255),    # #103882
    )

    # Paint Right-front face (rich emerald-teal side)
    fill_polygon_linear_gradient(
        img,
        [t_fr, t_br, b_br, b_fr],
        t_br,
        b_fr,
        (18, 178, 162, 255),   # #12B2A2
        (10, 74, 92, 255),     # #0A4A5C
    )

    # Paint Top face (luminous ice-sky gradient)
    fill_polygon_linear_gradient(
        img,
        [t_bl, t_br, t_fr, t_fl],
        t_bl,
        t_fr,
        (206, 240, 255, 255),  # #CEF0FF
        (56, 189, 248, 255),   # #38BDF8
    )

    # True 3D Recessed Pocket on Left-front face (y = +1, recessed inward to y = 0.76)
    p_l1 = P(-0.56, 1.0, 0.30)
    p_l2 = P(0.56, 1.0, 0.30)
    p_l3 = P(0.56, 1.0, -0.28)
    p_l4 = P(-0.56, 1.0, -0.28)
    p_in1 = P(-0.56, 0.72, 0.30)
    p_in2 = P(0.56, 0.72, 0.30)
    p_in3 = P(0.56, 0.72, -0.28)
    p_in4 = P(-0.56, 0.72, -0.28)

    pocket_mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(pocket_mask).polygon([p_l1, p_l2, p_l3, p_l4], fill=255)
    pocket_layer = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    # Back wall of pocket
    fill_polygon_linear_gradient(
        pocket_layer,
        [p_l1, p_l2, p_l3, p_l4],
        p_l1,
        p_l3,
        (9, 29, 72, 255),
        (15, 52, 114, 255),
    )
    # Visible bottom sill of recessed pocket (catches top light!)
    fill_polygon_linear_gradient(
        pocket_layer,
        [p_l4, p_l3, p_in3, p_in4],
        p_in4,
        p_l3,
        (82, 186, 245, 255),
        (36, 128, 212, 255),
    )
    # Visible right inner cheek of recessed pocket
    fill_polygon_linear_gradient(
        pocket_layer,
        [p_l2, p_l3, p_in3, p_in2],
        p_l2,
        p_in3,
        (11, 88, 120, 255),
        (8, 46, 78, 255),
    )
    clipped_pocket = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    clipped_pocket.paste(pocket_layer, (0, 0), pocket_mask)
    img.alpha_composite(clipped_pocket)

    # True 3D Recessed Circular Port on Right-front face (x = +1, depth to x = 0.68)
    r_rad = 0.40
    r_cy = 0.0
    r_cz = 0.02
    r_outer = [
        P(1.0, r_cy + r_rad * math.cos(2.0 * math.pi * i / 72.0), r_cz + r_rad * math.sin(2.0 * math.pi * i / 72.0))
        for i in range(72)
    ]
    r_inner = [
        P(0.62, r_cy + r_rad * math.cos(2.0 * math.pi * i / 72.0), r_cz + r_rad * math.sin(2.0 * math.pi * i / 72.0))
        for i in range(72)
    ]
    r_mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(r_mask).polygon(r_outer, fill=255)
    r_layer = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    # Lit cylinder bore wall
    fill_polygon_linear_gradient(
        r_layer,
        r_outer,
        P(1.0, -0.4, 0.45),
        P(1.0, 0.4, -0.45),
        (6, 38, 56, 255),
        (52, 204, 184, 255),
    )
    # Deep interior base of side bore
    fill_polygon_linear_gradient(
        r_layer,
        r_inner,
        P(0.62, -0.4, 0.4),
        P(0.62, 0.4, -0.4),
        (7, 20, 36, 255),
        (11, 40, 56, 255),
    )
    clipped_r = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    clipped_r.paste(r_layer, (0, 0), r_mask)
    img.alpha_composite(clipped_r)

    # 4. Central Cylindrical Through-Hole with Machined Chamfer Ring on Top Face
    chamfer_r = 0.56
    bore_r = 0.47
    chamfer_ring = [
        P(chamfer_r * math.cos(2 * math.pi * i / 96), chamfer_r * math.sin(2 * math.pi * i / 96), z_top)
        for i in range(96)
    ]
    top_ring = [
        P(bore_r * math.cos(2 * math.pi * i / 96), bore_r * math.sin(2 * math.pi * i / 96), z_top - 0.04)
        for i in range(96)
    ]
    inner_depth_z = z_top - 0.58
    bot_ring = [
        P(bore_r * math.cos(2 * math.pi * i / 96), bore_r * math.sin(2 * math.pi * i / 96), inner_depth_z)
        for i in range(96)
    ]

    # Chamfer bevel ring (metallic sheen)
    fill_polygon_linear_gradient(
        img,
        chamfer_ring,
        P(-chamfer_r, -chamfer_r, z_top),
        P(chamfer_r, chamfer_r, z_top),
        (64, 152, 214, 255),
        (224, 246, 255, 255),
    )

    bore_mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(bore_mask).polygon(top_ring, fill=255)
    bore_layer = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    fill_polygon_linear_gradient(
        bore_layer,
        top_ring,
        P(-bore_r, bore_r, z_top),
        P(bore_r, -bore_r, z_top),
        (9, 28, 62, 255),
        (56, 178, 232, 255),
    )
    fill_polygon_linear_gradient(
        bore_layer,
        bot_ring,
        P(-bore_r, -bore_r, inner_depth_z),
        P(bore_r, bore_r, inner_depth_z),
        (7, 14, 26, 255),
        (13, 25, 46, 255),
    )
    clipped_bore = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    clipped_bore.paste(bore_layer, (0, 0), bore_mask)
    img.alpha_composite(clipped_bore)

    # 5. Crisp B-Rep Topological Edges (wireframe overlay)
    edge_layer = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    ed = ImageDraw.Draw(edge_layer)
    outer_w = max(7, S // 165)
    inner_w = max(4, S // 270)
    edge_hi = (232, 248, 255, 240)
    edge_soft = (186, 230, 253, 185)

    # Outer silhouette & main B-Rep edges
    ed.line([t_bl, t_br, t_fr, t_fl, t_bl], fill=edge_hi, width=outer_w, joint="curve")
    ed.line([t_fl, b_fl, b_fr, b_br, t_br], fill=edge_soft, width=outer_w, joint="curve")
    ed.line([t_fr, b_fr], fill=edge_hi, width=outer_w)

    # Left pocket & right circle feature edges
    ed.line([p_l1, p_l2, p_l3, p_l4, p_l1], fill=(165, 226, 255, 190), width=inner_w, joint="curve")
    ed.line(r_outer + [r_outer[0]], fill=(120, 242, 224, 195), width=inner_w)

    # Chamfer & bore rim edges
    ed.line(chamfer_ring + [chamfer_ring[0]], fill=(224, 244, 255, 170), width=inner_w)
    ed.line(top_ring + [top_ring[0]], fill=edge_hi, width=max(5, S // 210))

    img.alpha_composite(edge_layer)

    # 6. Refined B-Rep Highlight Vertices (emerald glowing control nodes on key corners)
    node_layer = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    nd = ImageDraw.Draw(node_layer)
    key_vertices = [t_bl, t_br, t_fr, t_fl, b_fr]
    v_glow_r = S * 0.022
    v_ring_r = S * 0.0135
    v_core_r = S * 0.007

    node_glow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    ngd = ImageDraw.Draw(node_glow)
    for vx, vy in key_vertices:
        ngd.ellipse([vx - v_glow_r, vy - v_glow_r, vx + v_glow_r, vy + v_glow_r], fill=(52, 211, 153, 190))
    node_glow = node_glow.filter(ImageFilter.GaussianBlur(radius=int(S * 0.011)))
    img.alpha_composite(node_glow)

    for vx, vy in key_vertices:
        nd.ellipse([vx - v_ring_r, vy - v_ring_r, vx + v_ring_r, vy + v_ring_r], fill=(52, 211, 153, 255))
        nd.ellipse([vx - v_core_r, vy - v_core_r, vx + v_core_r, vy + v_core_r], fill=(240, 253, 250, 255))

    img.alpha_composite(node_layer)

    # Downsample with Lanczos for razor-sharp anti-aliasing
    return img.resize((final_size, final_size), Image.Resampling.LANCZOS)


def write_ico(img_1024: Image.Image, out_path: Path) -> None:
    """Write a multi-resolution Windows .ico containing crisp PNG frames."""
    sizes = [16, 24, 32, 48, 64, 128, 256]
    png_blobs: list[tuple[int, bytes]] = []
    for sz in sizes:
        resized = img_1024.resize((sz, sz), Image.Resampling.LANCZOS)
        buf = io.BytesIO()
        resized.save(buf, format="PNG", optimize=True)
        png_blobs.append((sz, buf.getvalue()))

    header = struct.pack("<HHH", 0, 1, len(png_blobs))
    offset = 6 + 16 * len(png_blobs)
    entries = bytearray()
    payload = bytearray()
    for sz, blob in png_blobs:
        dim = 0 if sz == 256 else sz
        entries.extend(struct.pack("<BBBBHHII", dim, dim, 0, 0, 1, 32, len(blob), offset))
        payload.extend(blob)
        offset += len(blob)

    out_path.write_bytes(header + bytes(entries) + bytes(payload))


def write_icns(img_1024: Image.Image, out_path: Path) -> None:
    """Write a standard macOS .icns container with PNG icon chunks (16..1024 Retina)."""
    # Standard macOS PNG-capable ICNS chunk types:
    # icp4=16, icp5=32, icp6=64, ic07=128, ic08=256, ic09=512, ic10=1024,
    # ic11=32(16@2x), ic12=64(32@2x), ic13=256(128@2x), ic14=512(256@2x)
    chunk_specs = [
        (b"icp4", 16),
        (b"ic11", 32),
        (b"icp5", 32),
        (b"ic12", 64),
        (b"icp6", 64),
        (b"ic07", 128),
        (b"ic13", 256),
        (b"ic08", 256),
        (b"ic14", 512),
        (b"ic09", 512),
        (b"ic10", 1024),
    ]
    cache: dict[int, bytes] = {}
    body = bytearray()
    for tag, sz in chunk_specs:
        if sz not in cache:
            resized = img_1024 if sz == 1024 else img_1024.resize((sz, sz), Image.Resampling.LANCZOS)
            buf = io.BytesIO()
            resized.save(buf, format="PNG", optimize=True)
            cache[sz] = buf.getvalue()
        data = cache[sz]
        body.extend(tag)
        body.extend(struct.pack(">I", 8 + len(data)))
        body.extend(data)

    total_len = 8 + len(body)
    out_path.write_bytes(b"icns" + struct.pack(">I", total_len) + bytes(body))


def write_svg(out_path: Path) -> None:
    """Write a matching vector SVG source of the CADViewer icon."""
    svg = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1024 1024" width="1024" height="1024">
  <defs>
    <radialGradient id="bg" cx="50%" cy="34%" r="68%">
      <stop offset="0%" stop-color="#1F2D44"/>
      <stop offset="50%" stop-color="#121926"/>
      <stop offset="100%" stop-color="#0B0F18"/>
    </radialGradient>
    <linearGradient id="topFace" x1="0%" y1="0%" x2="100%" y2="100%">
      <stop offset="0%" stop-color="#BAEAFF"/>
      <stop offset="100%" stop-color="#2EB2F5"/>
    </linearGradient>
    <linearGradient id="leftFace" x1="0%" y1="0%" x2="100%" y2="100%">
      <stop offset="0%" stop-color="#1D80E0"/>
      <stop offset="100%" stop-color="#113E8A"/>
    </linearGradient>
    <linearGradient id="rightFace" x1="100%" y1="0%" x2="0%" y2="100%">
      <stop offset="0%" stop-color="#0FA59B"/>
      <stop offset="100%" stop-color="#0B4E60"/>
    </linearGradient>
    <linearGradient id="boreWall" x1="0%" y1="100%" x2="100%" y2="0%">
      <stop offset="0%" stop-color="#0A2044"/>
      <stop offset="100%" stop-color="#38A8DE"/>
    </linearGradient>
    <clipPath id="boreClip">
      <ellipse cx="512" cy="378" rx="140" ry="81"/>
    </clipPath>
  </defs>
  <rect x="66" y="66" width="892" height="892" rx="230" fill="url(#bg)" stroke="#94A3B8" stroke-opacity="0.24" stroke-width="5"/>
  <!-- Left Face -->
  <polygon points="321,488 512,598 512,938 321,828" transform="translate(0,-110)" fill="url(#leftFace)"/>
  <!-- Right Face -->
  <polygon points="512,598 703,488 703,828 512,938" transform="translate(0,-110)" fill="url(#rightFace)"/>
  <!-- Top Face -->
  <polygon points="512,378 703,488 512,598 321,488" transform="translate(0,-110)" fill="url(#topFace)"/>
  <!-- Bore -->
  <g clip-path="url(#boreClip)">
    <ellipse cx="512" cy="378" rx="140" ry="81" fill="url(#boreWall)"/>
    <ellipse cx="512" cy="498" rx="140" ry="81" fill="#0B1629"/>
  </g>
  <ellipse cx="512" cy="378" rx="140" ry="81" fill="none" stroke="#E8F8FF" stroke-width="8"/>
  <!-- B-Rep Edges -->
  <polyline points="512,268 703,378 512,488 321,378 512,268" fill="none" stroke="#E8F8FF" stroke-width="9" stroke-linejoin="round"/>
  <polyline points="321,378 321,718 512,828 703,718 703,378" fill="none" stroke="#BAE6FD" stroke-opacity="0.8" stroke-width="9" stroke-linejoin="round"/>
  <line x1="512" y1="488" x2="512" y2="828" stroke="#E8F8FF" stroke-width="9"/>
  <!-- Measurement accent -->
  <line x1="422" y1="326" x2="602" y2="430" stroke="#34D399" stroke-width="8" stroke-linecap="round"/>
  <!-- B-Rep Highlight Vertices -->
  <g fill="#34D399">
    <circle cx="512" cy="268" r="16"/><circle cx="703" cy="378" r="16"/>
    <circle cx="512" cy="488" r="16"/><circle cx="321" cy="378" r="16"/>
    <circle cx="512" cy="828" r="16"/>
  </g>
  <g fill="#F0FDFA">
    <circle cx="512" cy="268" r="8"/><circle cx="703" cy="378" r="8"/>
    <circle cx="512" cy="488" r="8"/><circle cx="321" cy="378" r="8"/>
    <circle cx="512" cy="828" r="8"/>
  </g>
</svg>
"""
    out_path.write_text(svg, encoding="utf-8")


def main() -> None:
    ASSETS_DIR.mkdir(parents=True, exist_ok=True)
    print("Rendering 1024x1024 icon (2x supersampled)...")
    icon = render_icon(1024)

    png_path = ASSETS_DIR / "app-icon-1024.png"
    ico_path = ASSETS_DIR / "app.ico"
    icns_path = ASSETS_DIR / "AppIcon.icns"
    svg_path = ASSETS_DIR / "app-icon.svg"

    icon.save(png_path, format="PNG", optimize=True)
    write_ico(icon, ico_path)
    write_icns(icon, icns_path)
    write_svg(svg_path)

    for p in (png_path, ico_path, icns_path, svg_path):
        print(f"  Generated {p.relative_to(REPO_ROOT)} ({p.stat().st_size:,} bytes)")


if __name__ == "__main__":
    main()
