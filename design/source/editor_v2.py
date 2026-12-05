# Editor de Planos v2 — Paredes curvas y tamaños (L33/D33, L34/D34). Propuesta pendiente de aprobación.
# Genera una página REST JSON que se añade a RackPulse.figcraft con file.import (no regenera las páginas previas).
import json, math, sys
import ui
from comp import *
from reg import other
from mods import toolrail

SW, SH = 1920, 1080
ui.W = SW                                  # shell() lee ui.W: pantallas de 1920 × 1080
GAPX, GAPY = 200, 260
TITLES = {"ed": "Editor de Planos v2 · Planta HQ/27 (paredes curvas y grosores)",
          "wall": "Editor de Planos v2 · Herramienta Pared curva + Propiedades de pared"}
SIDS = {(th, k): f"33:{i*10+j+1}" for i, th in enumerate(["light", "dark"]) for j, k in enumerate(["ed", "wall"])}
CODE = {"ed": 33, "wall": 34}

ICONS.update({
 "ToolSelect": "M4,2 L16,11 L10.5,11.8 L13.5,18 L11.3,19 L8.3,12.8 L4,16.5 Z",
 "ToolWall": "M1,7 H5 V13 H1 Z M15,7 H19 V13 H15 Z M5,8.5 H15 V11.5 H5 Z",
 "ToolArc": "M2,16 A8,8 0 0 1 18,16 L15,16 A5,5 0 0 0 5,16 Z",
 "ToolCable": "M3,2 H6 V14 H18 V17 H3 Z M13,4 H18 V9 H13 Z",
 "CollapseL": "M3,3 H5 V17 H3 Z M7,10 L13,4 V8 H18 V12 H13 V16 Z",
 "CollapseR": "M15,3 H17 V17 H15 Z M13,10 L7,4 V8 H2 V12 H7 V16 Z",
 "Plc": "M3,3 H17 V17 H3 Z M4.5,4.5 H15.5 V15.5 H4.5 Z M6,6 H9 V9 H6 Z M11,6 H14 V9 H11 Z M6,11 H14 V12.5 H6 Z",
 "Screen": "M1,4 H19 V15 H1 Z M2.5,5.5 H17.5 V13.5 H2.5 Z M8,15 H12 V17 H8 Z M5,17 H15 V18.5 H5 Z",
 "Upload": "M10,2 L15,7 H11.5 V13 H8.5 V7 H5 Z M3,15 H17 V18 H3 Z",
 "Magnet": "M3,3 H7 V10 A3,3 0 0 0 13,10 V3 H17 V10 A7,7 0 0 1 3,10 Z",
 "Flip": "M2,7 L6,3 V5.5 H14 V8.5 H6 V11 Z M18,13 L14,9 V11.5 H6 V14.5 H14 V17 Z",
 "Rotate": "M10,2 A8,8 0 1 1 2.3,12 L5.2,11.2 A5,5 0 1 0 10,5 V8 L5,3.5 L10,-1 Z",
 "Scale": "M2,2 H9 V5 H5 V9 H2 Z M18,18 H11 V15 H15 V11 H18 Z M6,12 L12,6 L14,8 L8,14 Z",
})
# Colores del plano (propuestos como tokens RpPlan* en Themes/Colors.xaml)
PC = {"light": dict(bg="#FAFAF8", grid="#D9DCE1", wall="#2F343B", room="#F2C894", roomop=0.34, room2="#EFB97A", out="#9EA5AF", outop=0.38,
                    cad="#7D8590", conn="#E07B00", sel="#7C4DDB", note="#FFF6D6"),
      "dark": dict(bg="#16191E", grid="#272B33", wall="#D9DDE3", room="#C98A4B", roomop=0.22, room2="#D99A55", out="#5C6470", outop=0.42,
                   cad="#6B7380", conn="#FFAB00", sel="#B07CFF", note="#3A3320")}
CM = 0.26                                    # 26 px por metro → grosor en px = cm × 0.26
TH = {"ext": 35, "str": 25, "std": 15, "tab": 10, "gls": 8}

# ---------------------------------------------------------------- geometría
def pt(cx, cy, r, a):
    return (cx + r * math.cos(math.radians(a)), cy + r * math.sin(math.radians(a)))

def arcpts(cx, cy, r, a0, a1, step=1.6):
    n = max(2, int(abs(math.radians(a1 - a0)) * r / step) + 1)
    return [pt(cx, cy, r, a0 + (a1 - a0) * i / n) for i in range(n + 1)]

def poly(polys, color, name="Forma", op=None, fop=None, rule="NONZERO"):
    if polys and isinstance(polys[0][0], (int, float)): polys = [polys]
    xs = [p[0] for pl in polys for p in pl]; ys = [p[1] for pl in polys for p in pl]
    x0, y0 = min(xs), min(ys); w = max(max(xs) - x0, 0.5); h = max(max(ys) - y0, 0.5)
    d = " ".join("M" + " L".join(f"{p[0]-x0:.2f} {p[1]-y0:.2f}" for p in pl) + " Z" for pl in polys)
    n = {"id": nid(), "type": "VECTOR", "name": name, "absoluteBoundingBox": bb(x0, y0, w, h), "size": {"x": w, "y": h},
         "fills": [paint(color, fop)], "fillGeometry": [{"path": d, "windingRule": rule}]}
    if op is not None: n["opacity"] = op
    return n

def band(pts, w):
    """Polilínea → contorno de grosor w (juntas en inglete simples)."""
    L, R = [], []
    for i, p in enumerate(pts):
        a = pts[max(i - 1, 0)]; b = pts[min(i + 1, len(pts) - 1)]
        dx, dy = b[0] - a[0], b[1] - a[1]; l = math.hypot(dx, dy) or 1
        nx, ny = -dy / l * w / 2, dx / l * w / 2
        L.append((p[0] + nx, p[1] + ny)); R.append((p[0] - nx, p[1] - ny))
    return L + R[::-1]

WALLV = {}
ZW = [1.0]                                   # zoom actual del lienzo: el grosor dibujado escala con él
def wall_line(p, q, cm, color, name):
    return poly(band([p, q], cm * CM * ZW[0]), color, f"Pared recta · {cm} cm · {name}")

def wall_arc(cx, cy, r, a0, a1, cm, color, name):
    w = cm * CM * ZW[0]; o = arcpts(cx, cy, r + w / 2, a0, a1); i = arcpts(cx, cy, r - w / 2, a0, a1)
    return poly(o + i[::-1], color, f"Pared curva · {cm} cm · {name}")

def glass_arc(cx, cy, r, a0, a1, color, name):
    w = TH["gls"] * CM * ZW[0] + 1; k = []; lw = 0.5 * max(1, ZW[0] * 0.8)
    for s in (-1, 1):
        rr = r + s * w / 2; o = arcpts(cx, cy, rr + lw, a0, a1); i = arcpts(cx, cy, rr - lw, a0, a1)
        k.append(o + i[::-1])
    for a in range(int(a0), int(a1) + 1, 6):                          # montantes
        k.append(band([pt(cx, cy, r - w / 2, a), pt(cx, cy, r + w / 2, a)], 1))
    return poly(k, color, f"Mampara acristalada (doble trazo) · 8 cm · {name}")

def dashed(pts, color, w=1.2, on=5, off=4, name="Línea discontinua", op=None):
    segs = []; cur = []; acc = 0; draw = True
    for a, b in zip(pts, pts[1:]):
        L = math.hypot(b[0] - a[0], b[1] - a[1]); pos = 0
        while pos < L:
            lim = (on if draw else off) - acc; step = min(lim, L - pos)
            p = (a[0] + (b[0] - a[0]) * pos / L, a[1] + (b[1] - a[1]) * pos / L)
            q = (a[0] + (b[0] - a[0]) * (pos + step) / L, a[1] + (b[1] - a[1]) * (pos + step) / L)
            if draw: cur += [p, q] if not cur else [q]
            pos += step; acc += step
            if acc >= (on if draw else off) - 1e-6:
                if draw and len(cur) > 1: segs.append(band(cur, w))
                cur = []; acc = 0; draw = not draw
    if draw and len(cur) > 1: segs.append(band(cur, w))
    return poly(segs, color, name, op=op)

def solid(pts, color, w=2, name="Línea", op=None):
    return poly([band([a, b], w) for a, b in zip(pts, pts[1:])], color, name, op=op)

def circle_ring(cx, cy, r, w, color, name, op=None):
    return poly([arcpts(cx, cy, r + w / 2, 0, 360), arcpts(cx, cy, r - w / 2, 360, 0)], color, name, op=op)

def rot_rect(cx, cy, w, h, a):
    c, s = math.cos(math.radians(a)), math.sin(math.radians(a))
    return [(cx + x * c - y * s, cy + x * s + y * c) for x, y in [(-w/2, -h/2), (w/2, -h/2), (w/2, h/2), (-w/2, h/2)]]

def vtext(s, x, y, size, color, weight=700, name=None):
    """Texto vertical (pestañas colapsables): (x, y) es la esquina del texto ya girado. build_figcraft gira 90° sobre su centro."""
    tw = twidth(s, size, SEG, weight) + 2; h = round(size * 1.33)
    cx, cy = x + h / 2, y + tw / 2
    return text(s, cx - tw / 2, cy - h / 2, size, color, weight, name="VTXT · " + (name or s))

# ---------------------------------------------------------------- plano arquitectónico
def plan(th, k, cx, cy, R, zoom=1.0, l34=False):
    t = T[th]; p = PC[th]; Z = zoom; ZW[0] = Z; fs = 10 * min(Z, 1.3)
    bx = cx + 40 * Z; cl = cx - 28 * Z; ct, cb = cy - 66 * Z, cy + 66 * Z     # límite del área alquilada y núcleo
    wing_l, wing_b = cx - 75 * Z, cy + R + 95 * Z
    a_b = math.degrees(math.acos((bx - cx) / R))
    r_core, r_in, r_out = R * 0.44, R * 0.56, R - TH["ext"] * CM * Z / 2
    # --- fondo CAD tenue (opacidad 50 %) ---
    k.append(dashed(arcpts(cx, cy, R * 0.86, 0, 360, 3), p["cad"], 0.8, 3, 5, "CAD · eje de fachada", op=0.5))
    for a in range(-80, 81, 16):
        k.append(solid([pt(cx, cy, R * 0.45, a), pt(cx, cy, R - 6, a)], p["cad"], 0.8, "CAD · tabiquería ajena", op=0.45))
    k.append(solid(arcpts(cx, cy, R * 0.45, -80, 80, 3), p["cad"], 0.8, "CAD · pasillo ajeno", op=0.45))
    # --- áreas ---
    gray = arcpts(cx, cy, R, -a_b, a_b)
    k.append(poly(gray + [(bx, cy + R * math.sin(math.radians(a_b)))], p["out"], "Área fuera de alcance (no alquilada)", fop=p["outop"]))
    k.append(text("FUERA DEL ÁREA ALQUILADA", cx + R * 0.26, cy - 8 * Z, fs, t["text2"], 700, name="Etiqueta área fuera de alcance"))
    rooms = [("Open Space 01", 109, 122), ("Sala Reuniones", 122, 154), ("Despacho 03", 154, 180), ("Despacho 04", 180, 206),
             ("Open Space 02", 206, 238), ("Sala Focus", 238, 270)]
    for i, (nm, a0, a1) in enumerate(rooms):
        o = arcpts(cx, cy, r_out, a0, a1); ii = arcpts(cx, cy, r_in, a1, a0)
        k.append(poly(o + ii, p["room2"] if i % 2 else p["room"], f"Sala · {nm} (lados rectos + arcos)", fop=p["roomop"]))
    o = arcpts(cx, cy, r_out, 270, 360 - a_b); k.append(poly(o + [(bx, ct), (cx, ct)], p["room"], "Sala · Open Space 03 (polígono mixto)", fop=p["roomop"]))
    corr = arcpts(cx, cy, r_in, 100, 260) + arcpts(cx, cy, r_core, 260, 100)
    k.append(poly(corr, p["room"], "Pasillo curvo", fop=p["roomop"] * 0.55))
    inner = [("Aseos", 212, 258), ("SL · MDF", 148, 212), ("Cocina", 102, 148)]
    for nm, a0, a1 in inner:
        o = arcpts(cx, cy, r_core, a0, a1)
        k.append(poly(o + [(cl, o[-1][1]), (cl, o[0][1])], p["room2"] if nm == "SL · MDF" else p["room"], f"Sala · {nm}", fop=p["roomop"]))
    k.append(poly([(wing_l, cy + math.sqrt(R*R - (75*Z)**2)), (wing_l, wing_b), (bx, wing_b), (bx, cb), (cl, cb)],
                  p["room"], "Sala · Recepción / Sala Juntas (ala)", fop=p["roomop"]))
    # --- mobiliario CAD (tenue) ---
    for nm, a0, a1 in rooms[:5]:
        for f in (0.25, 0.75):
            a = a0 + (a1 - a0) * f
            for rr in (0.66, 0.90):
                c = pt(cx, cy, R * rr, a)
                k.append(poly(rot_rect(c[0], c[1], 1.2 * 26 * Z, 0.6 * 26 * Z, a + 90), p["cad"], "CAD · puesto de trabajo", op=0.30))
    for i in range(4):
        y0 = cy - 60 * Z + i * 30 * Z
        k.append(poly([(cl + 10 * Z, y0), (bx - 10 * Z, y0), (bx - 10 * Z, y0 + 24 * Z), (cl + 10 * Z, y0 + 24 * Z)], p["cad"], "CAD · núcleo (ascensor / escalera)", op=0.28))
    # --- paredes ---
    wc = p["wall"]
    a_w = math.degrees(math.acos((wing_l - cx) / R))
    k.append(wall_arc(cx, cy, r_out, a_w, 360 + a_b, TH["ext"], wc, "Muro exterior perimetral curvo"))
    k.append(wall_arc(cx, cy, r_core, 100, 260, TH["str"], wc, "Muro estructural curvo (núcleo)"))
    k.append(glass_arc(cx, cy, r_in, 100, 260, wc, "Mampara curva del pasillo"))
    for a, cm in [(122, TH["tab"]), (154, TH["std"]), (180, TH["str"]), (206, TH["std"]), (238, TH["tab"])]:
        k.append(wall_line(pt(cx, cy, r_in, a), pt(cx, cy, r_out, a), cm, wc, f"radial {a}°"))
    k.append(wall_line((cx, ct), (cx, cy - R + 4), TH["tab"], wc, "Open Space 03 / Sala Focus"))
    for a in (148, 212):
        q = pt(cx, cy, r_core, a); k.append(wall_line(q, (cl, q[1]), TH["tab"], wc, f"interior {a}°"))
    core = [(cl, ct), (bx, ct), (bx, cb), (cl, cb)]
    for a_, b_ in zip(core, core[1:] + core[:1]): k.append(wall_line(a_, b_, TH["str"], wc, "núcleo"))
    ys = R * math.sin(math.radians(a_b))
    k.append(wall_line((bx, ct), (bx, cy - ys + 3), TH["str"], wc, "límite área alquilada (norte)"))
    k.append(wall_line((bx, cb), (bx, cy + ys - 3), TH["str"], wc, "límite área alquilada (sur)"))
    k.append(wall_line((wing_l, cy + math.sqrt(R * R - (75 * Z) ** 2) - 3), (wing_l, wing_b), TH["ext"], wc, "fachada ala oeste"))
    k.append(wall_line((bx, cy + ys - 3), (bx, wing_b), TH["ext"], wc, "fachada ala este"))
    k.append(wall_line((wing_l - 4 * Z, wing_b), (bx + 4 * Z, wing_b), TH["ext"], wc, "fachada ala sur"))
    rc = (wing_l + 4 * Z, wing_b - 4 * Z); rr_ = 60 * Z
    k.append(wall_arc(rc[0], rc[1], rr_, 270, 360, TH["std"], wc, "Partición curva recepción 90°"))
    pc_ = pt(cx, cy, R * 0.75, 238)
    if not l34: k.append(wall_arc(pc_[0], pc_[1], 22 * Z, 58, 238, TH["tab"], wc, "Pod curvo semicírculo 180°"))
    # --- rótulos ---
    for nm, a0, a1 in rooms:
        lx, ly = pt(cx, cy, R * (0.65 if (l34 and nm == "Open Space 02") else 0.80), (a0 + a1) / 2 + (-2 if nm == "Sala Focus" else 0))
        if nm == "Open Space 01": lx, ly = pt(cx, cy, R * 0.80, 113)
        k.append(text(nm, lx - twidth(nm, fs, SEG, 600) / 2, ly - fs * 0.7, fs, t["text"], 600, name=f"Etiqueta sala {nm}", op=0.75))
    k.append(text("Open"+chr(10)+"Space 03" if Z > 1.5 else "OS 03", cx + 6 * Z, cy - R * 0.66, fs, t["text"], 600, name="Etiqueta sala Open Space 03", op=0.75, lh=fs * 1.25))
    lx, ly = pt(cx, cy, (r_core + r_in) / 2, 240); k.append(text("Pasillo", lx - twidth("Pasillo", 9 * min(Z, 1.3)) / 2, ly - 6 * min(Z, 1.3), 9 * min(Z, 1.3), t["text2"], name="Etiqueta pasillo"))
    k.append(text("SL · MDF", cx - 80 * Z, cy - 50 * Z, 9 * min(Z, 1.3), t["text2"], 700, name="Etiqueta sala SL · MDF"))
    k.append(text("Recepción", wing_l + 50 * Z, cy + R + 14 * Z, fs, t["text"], 600, name="Etiqueta sala Recepción", op=0.75))
    k.append(text("Mostrador", wing_l + 8 * Z, wing_b - 20 * Z, 9 * min(Z, 1.3), t["text2"], 600, name="Etiqueta Mostrador curvo"))
    for a in (138, 166, 194, 222):
        c = pt(cx, cy, r_in, a); k.append(poly(rot_rect(c[0], c[1], 4 * Z, 16 * Z, a), p["bg"], "Puerta (hueco)"))
    return dict(bx=bx, cl=cl, wing_l=wing_l, wing_b=wing_b, r_in=r_in, r_core=r_core, r_out=r_out, a_b=a_b, rc=rc, pod=pc_)

def devpin(th, k, x, y, kind, label, green=False, sel=False, lbl_side="below"):
    t = T[th]; p = PC[th]; s = 20
    if sel: k.append(circle_ring(x, y, 15, 2.5, p["sel"], f"Selección · {label}"))
    k.append(ellipse(f"Pin equipo · {label}", x - s/2, y - s/2, s, s, fill=t["up"] if green else t["text"], stroke=t["surface"], sw=1.5, salign="OUTSIDE"))
    k.append(devicon(kind, x - 6, y - 6, 12, t["on"] if green else t["canvas"]))
    if lbl_side == "below": k.append(text(label, x - twidth(label, 9, MONO) / 2, y + 12, 9, t["text"], 700, MONO, name=f"Etiqueta {label}"))
    else: k.append(text(label, x + 14, y - 7, 9, t["text"], 700, MONO, name=f"Etiqueta {label}"))

def outlet(th, k, x, y, label, sel=False):
    t = T[th]; p = PC[th]
    if sel: k.append(circle_ring(x, y, 11, 2, p["sel"], f"Selección · {label}"))
    k.append(ellipse(f"Roseta · {label}", x - 7, y - 7, 14, 14, fill=t["surface"], stroke=t["text2"], sw=1.2))
    k.append(rect("Roseta núcleo", x - 3, y - 3, 6, 6, fill=t["text2"], r=1))
    k.append(text(label, x + 10, y - 7, 9, t["text2"], 600, MONO, name=f"Etiqueta {label}"))

def tag(th, k, x, y, s, color=None, fill=None, fs=10, name=None, bold=True, mono=False):
    t = T[th]; c = color or t["text"]; w = twidth(s, fs, MONO if mono else SEG, 700 if bold else 400) + 14
    k.append(rect(name or f"Etiqueta · {s}", x, y, w, fs + 10, fill=fill or t["elev"], stroke=c if fill is None else None, r=(fs + 10) / 2, effects=shadow(t["shadow"], 1, 4)))
    k.append(text(s, x + 7, y + 4, fs, t["on"] if fill else c, 700 if bold else 400, MONO if mono else SEG))
    return w

def axes(th, k, cx, cy, R, x0, y0, x1, y1, Z=1.0, skip_r=False):
    t = T[th]; p = PC[th]
    xs = [cx - R * 0.85 + i * R * 0.283 for i in range(7)]; ys = [cy - R * 0.80 + i * R * 0.40 for i in range(6)]
    for i, x in enumerate(xs):
        if x < x0 + 70 or x > x1 - 20: continue
        k.append(dashed([(x, y0 + 30), (x, y1 - 30)], p["grid"], 1, 6, 6, "Eje de rejilla vertical"))
        for yy in ((y1 - 26,) if Z > 1.5 else (y0 + 6, y1 - 26)):
            if yy > y1 - 26 + 0.1: continue
            k.append(ellipse(f"Eje ({i+1})", x - 9, yy, 18, 18, fill=p["bg"], stroke=t["text2"], sw=1))
            k.append(text(str(i + 1), x - 9, yy + 3, 10, t["text2"], 600, w=18, align="CENTER"))
    for i, y in enumerate(ys):
        if y < y0 + 30 or y > y1 - 30: continue
        k.append(dashed([(x0 + 72, y), (x1 - 30, y)], p["grid"], 1, 6, 6, "Eje de rejilla horizontal"))
        for xx in ((x0 + 61,) if (skip_r and y < y0 + 270) else (x0 + 61, x1 - 26)):
            k.append(ellipse(f"Eje ({'ABCDEF'[i]})", xx, y - 9, 18, 18, fill=p["bg"], stroke=t["text2"], sw=1))
            k.append(text("ABCDEF"[i], xx, y - 6, 10, t["text2"], 600, w=18, align="CENTER"))

# ---------------------------------------------------------------- piezas de la pantalla
def btn12(th, x, y, w, label, danger=False, ic=None):
    t = T[th]; c = t["down"] if danger else t["text"]
    b = frame(f"Button/Subtle · {label}", x, y, w, 30, stroke=t["border"], r=6, fill=t["surface"])
    tx = x + 12
    if ic: b["children"].append(devicon(ic, x + 10, y + 8, 14, c) if ic in ICONS else glyph(ic, x + 10, y + 8, 13, c)); tx = x + 30
    b["children"].append(text(label, tx, y + 7, 12, c, 600 if danger else 400)); return b

def lib_panel(th, k, X, Y, collapsed=False, link=None):
    t = T[th]; y0 = Y + 152
    if collapsed:
        x = X + 221
        s = frame("Pestaña colapsada · LIBRERÍA DE EQUIPOS (expandir)", x, y0, 28, SH - 152, fill=t["surface"], link=link); kk = s["children"]
        kk.append(rect("Borde", x + 27, y0, 1, SH - 152, fill=t["border"]))
        kk.append(icon("CollapseR", x + 6, y0 + 10, 16, t["text2"], "Icono expandir panel"))
        kk.append(vtext("LIBRERÍA DE EQUIPOS", x + 7, y0 + 40, 11, t["text2"], name="Pestaña vertical librería"))
        k.append(s); return x + 28
    x = X + 221; w = 240
    c = frame("Panel colapsable · LIBRERÍA DE EQUIPOS", x, y0, w, SH - 152, fill=t["surface"]); kk = c["children"]
    kk.append(text("Librería de equipos", x + 16, y0 + 14, 14, t["text"], 600))
    kk.append(text("Arrastra un equipo a una sala\npara añadirlo.", x + 16, y0 + 36, 11, t["text2"], lh=15))
    kk.append(searchbox(th, x + 16, y0 + 72, w - 32, None, "Buscar equipo"))
    items = [("Rack", "Rack"), ("Switch", "Switch"), ("Access Point", "AccessPoint"), ("Cámara", "IpCamera"), ("Roseta de telecom.", "WallOutlet"),
             ("Impresora", "Printer"), ("Teléfono", G["phone"]), ("Desktop", "Pc"), ("Laptop", G["laptop"]), ("ISP Uplink", G["globe"]),
             ("Router LTE", "Router"), ("Panel control de acceso", G["lock"]), ("PLC", "Plc"), ("Pantalla", "Screen")]
    for i, (lab, ic) in enumerate(items):
        yy = y0 + 116 + i * 40
        it = frame(f"Librería/{lab} (arrastrable)", x + 12, yy, w - 24, 34, stroke=t["border"], r=6, fill=t["canvas"])
        it["children"] += [devicon(ic, x + 24, yy + 9, 16, t["text2"]), text(lab, x + 50, yy + 8, 13, t["text"])]
        kk.append(it)
    k.append(c)
    s = frame("Pestaña · LIBRERÍA DE EQUIPOS (colapsar)", x + w, y0, 28, SH - 152, fill=t["surface"], link=link); sk = s["children"]
    sk.append(rect("Borde", x + w, y0, 1, SH - 152, fill=t["border"])); sk.append(rect("Borde", x + w + 27, y0, 1, SH - 152, fill=t["border"]))
    sk.append(icon("CollapseL", x + w + 6, y0 + 10, 16, t["text2"], "Icono colapsar panel"))
    sk.append(vtext("LIBRERÍA DE EQUIPOS", x + w + 7, y0 + 40, 11, t["text2"], name="Pestaña vertical librería"))
    k.append(s); return x + w + 28

def header(th, k, X, Y, links):
    t = T[th]; x = X + 240
    k.append(rect("Fondo cabecera", X + 221, Y + 32, SW - 221, 120, fill=t["canvas"]))
    k.append(text("Headquarter", x, Y + 44, 20, t["text"], 600, name="Header/Title"))
    k += crumbs(th, x, Y + 74, ["PBX", "Locales", "HQ", "27"], {"PBX": "x", "Locales": "x", "HQ": "x"}) if False else crumbs(th, x, Y + 74, ["PBX", "Locales", "HQ", "27"])
    for i, (g, tip) in enumerate([(G["info"], "Información"), (G["edit"], "Modo edición"), (G["map"], "Mostrar/ocultar plano"), (G["cols"], "Atajos de teclado"), (G["folder"], "Documentación")]):
        k.append(iconbtn(th, SW + X - 216 + i * 40, Y + 52, g, tip=tip, active=(i == 1)))
    k.append(rect("Divider", X + 221, Y + 111, SW - 221, 1, fill=t["border"]))
    # pestañas de planta
    for i, fl in enumerate(["27", "28", "29"]):
        xx = x + i * 42; sel = i == 0
        f = frame(f"Planta {fl}" + (" (activa)" if sel else ""), xx, Y + 118, 34, 28, fill=t["accent"] if sel else None, r=6)
        f["children"].append(text(fl, xx, Y + 124, 13, t["on"] if sel else t["text"], 600, w=34, align="CENTER")); k.append(f)
    k.append(button(th, 1600 + X - 250, Y + 116, "Planta", glyph_ch=G["add"], w=100))
    k.append(button(th, 1600 + X - 140, Y + 116, "Equipo", primary=True, glyph_ch=G["add"], w=112))
    k.append(rect("Divider", X + 221, Y + 151, 1600 - 221, 1, fill=t["border"]))

def toolbar(th, k, x, y, active, links):
    tools = [("ToolSelect", "Seleccionar / mover (V)", active == "sel", links.get("sel")), ("ToolWall", "Pared recta (W)", active == "wall", None),
             ("ToolArc", "Pared curva · arco (A)", active == "arc", links.get("arc")), ("PolyTool", "Dibujar sala (R)", False, None),
             ("ToolCable", "Trazado de cable UTP · L ortogonal (C)", False, None), ("|", "", False),
             (G["zin"], "Acercar (+)", False), (G["zout"], "Alejar (−)", False), ("Rotate", "Rotar / restablecer", False), (G["fit"], "Encuadrar (Fit to view)", False)]
    k.append(toolrail(th, x, y, tools))

def dock(th, k, x, y, w, h, collapsed=False):
    t = T[th]; p = PC[th]
    c = frame("Panel inferior colapsable · EQUIPOS Y CONEXIONES" + (" (colapsado)" if collapsed else ""), x, y, w, h, fill=t["surface"]); kk = c["children"]
    kk.append(rect("Borde", x, y, w, 1, fill=t["border"]))
    kk.append(glyph(G["cols"], x + 14, y + 13, 13, t["text2"], "Glyph panel"))
    kk.append(text("EQUIPOS Y CONEXIONES", x + 38, y + 11, 12, t["text"], 700))
    if collapsed:
        kk.append(text("24 equipos · 31 conexiones · selección: pared W-27-014", x + 210, y + 12, 12, t["text2"]))
        kk.append(iconbtn(th, x + w - 44, y + 4, G["up"], tip="Expandir panel")); k.append(c); return
    kk.append(iconbtn(th, x + w - 44, y + 4, G["openw"], tip="Expandir ↗"))
    tx = x + 14
    for it in ["EQUIPOS", "CONEXIONES"]:
        sel = it == "CONEXIONES"; tw = twidth(it, 11, SEG, 700) + 22
        kk.append(rect("Pestaña " + it, tx, y + 38, tw, 24, fill=t["text"] if sel else None, r=12))
        kk.append(text(it, tx + 11, y + 42, 11, t["canvas"] if sel else t["text2"], 700)); tx += tw + 6
    cols = [("Origen", 360), ("Vía", 380), ("Destino", 300)]; xs = []; cx_ = x + 16
    for lab, cw in cols: xs.append(cx_); cx_ += cw
    for (lab, cw), cx_ in zip(cols, xs): kk.append(text(lab, cx_, y + 74, 12, t["text2"], 600))
    kk.append(rect("Divider", x, y + 94, w, 1, fill=t["border"]))
    rows = [("HQ/27/SL/RK02/PP01/01", "HQ/27/SL/MDF/A/01", "HQ/27/OS1/A/01"), ("HQ/27/SL/MDF/A/02", "—", "HQ/27/OS1/A/02"),
            ("HQ/27/SL/MDF/SW02/13", "PBX01/21  ›  HQ/27/SL/MDF/A/03", "HQ/27/OS2/AP01/01"), ("HQ/27/SL/MDF/SW02/15", "HQ/27/SL/MDF/PBX01/10", "HQ/27/SR/A/04"),
            ("HQ/27/SL/MDF/A/13", "—", "HQ/27/REC/CAM01/01")]
    for i, r in enumerate(rows):
        ry = y + 95 + i * 32; sel = i == 2
        if sel: kk.append(rect("Fila seleccionada (sincronizada con el plano)", x, ry, w, 32, fill=t["accent"], fop=0.10))
        kk.append(rect("Divider fila", x, ry + 31, w, 1, fill=t["border"], fop=0.6))
        if sel: kk.append(ellipse("Punto de color de la conexión", xs[0] - 2, ry + 12, 9, 9, fill=p["sel"]))
        for j, (v, cx_) in enumerate(zip(r, xs)):
            kk.append(text(v, cx_ + (12 if (sel and j == 0) else 0), ry + 8, 12, t["text"] if (sel or j == 2) else t["text2"], 600 if sel else 400, MONO))
    k.append(c)

def right_strip(th, k, x, y, label):
    t = T[th]
    s = frame(f"Pestaña · {label} (colapsar)", x, y, 28, SH - 112, fill=t["surface"]); sk = s["children"]
    sk.append(rect("Borde", x, y, 1, SH - 112, fill=t["border"]))
    sk.append(icon("CollapseR", x + 6, y + 10, 16, t["text2"], "Icono colapsar panel derecho"))
    sk.append(vtext(label, x + 7, y + 40, 11, t["text2"], name="Pestaña vertical derecha"))
    k.append(s)

def floor_settings(th, k, X, Y):
    t = T[th]; p = PC[th]; x = X + 1600; y = Y + 112; w = 320; ix = x + 20; iw = w - 40
    c = frame("Panel derecho colapsable · AJUSTES DE PLANTA (HQ/27)", x, y, w, SH - 112, fill=t["surface"]); kk = c["children"]
    kk.append(text("AJUSTES DE PLANTA", ix, y + 14, 12, t["text2"], 700)); kk.append(iconbtn(th, x + w - 44, y + 6, G["more"], tip="Más"))
    kk.append(text("HQ/27", ix, y + 34, 16, t["text"], 700, MONO))
    kk.append(rect("Divider", x, y + 64, w, 1, fill=t["border"]))
    yy = y + 78; kk += section_label(th, ix, yy, "AJUSTES", iw)
    yy += 26; a, _ = field(th, ix, yy, 132, "ID", "27", req=True, mono=True); b, dh = field(th, ix + 148, yy, 132, "Nivel", "27", mono=True); kk += a + b
    yy += dh; a, dh = field(th, ix, yy, iw, "Nombre", "Planta 27"); kk += a
    yy += dh; a, dh = field(th, ix, yy, iw, "Responsable", "Sin asignar", kind="combo"); kk += a
    yy += dh; kk.append(text("Plano de planta", ix, yy, 12, t["text"], 600))
    kk.append(btn12(th, ix, yy + 20, iw, "Reemplazar plano", ic="Upload")); kk.append(text("PNG, JPG, WEBP · máx. 20 MB", ix, yy + 56, 11, t["text2"]))
    yy += 82; kk += slider(th, ix, yy, iw, "Opacidad del plano", 50)
    yy += 52; kk += slider(th, ix, yy, iw, "Contraste del plano", 100)
    yy += 54; kk.append(btn12(th, ix, yy, iw, "Reescalar plano (escala 1:50 · 1 m = 26 px)", ic="Scale"))
    yy += 48; kk.append(rect("Divider", x, yy, w, 1, fill=t["border"]))
    yy += 14; kk += section_label(th, ix, yy, "NOTAS", iw)
    yy += 24; kk.append(rect("Nota (vacía)", ix, yy, iw, 78, fill=p["note"], r=6, stroke=t["poe"], fop=None))
    kk.append(text("Añade tu primera nota…", ix + 12, yy + 14, 12, t["text2"]))
    kk.append(glyph(G["edit"], ix + 12, yy + 48, 12, t["accent"], "Glyph editar")); kk.append(text("Editar", ix + 30, yy + 46, 12, t["accent"], 600))
    k.append(c)

def wall_props(th, k, X, Y):
    t = T[th]; p = PC[th]; x = X + 1600; y = Y + 112; w = 320; ix = x + 20; iw = w - 40
    c = frame("Panel derecho contextual · PROPIEDADES DE PARED", x, y, w, SH - 112, fill=t["surface"]); kk = c["children"]
    kk.append(text("PROPIEDADES DE PARED", ix, y + 14, 12, t["accent"], 700)); kk.append(iconbtn(th, x + w - 44, y + 6, G["close"], tip="Cerrar (vuelve a Ajustes de planta)"))
    kk.append(text("W-27-014 · Pared curva", ix, y + 34, 15, t["text"], 700, MONO))
    kk.append(rect("Divider", x, y + 64, w, 1, fill=t["border"]))
    yy = y + 76; kk += section_label(th, ix, yy, "GEOMETRÍA", iw, collapse=False)
    sk, _ = seg(th, ix, yy + 20, ["Recta", "Curva (Arco)", "Bézier libre"], "Curva (Arco)", name="Geometría"); kk += sk
    yy += 66; kk += section_label(th, ix, yy, "GRADO DE CURVATURA", iw, collapse=False)
    # deslizador −180° … +180°
    ty = yy + 30; frac = (90 + 180) / 360
    kk.append(rect("Slider/Track", ix, ty, iw, 4, fill=t["border"], r=2))
    kk.append(rect("Slider/Fill (0° → 90°)", ix + iw / 2, ty, iw * (frac - 0.5), 4, fill=t["accent"], r=2))
    kk.append(rect("Marca 0°", ix + iw / 2 - 0.5, ty - 5, 1, 14, fill=t["text2"]))
    tx = ix + iw * frac
    kk.append(ellipse("Slider/Thumb", tx - 9, ty - 7, 18, 18, fill=t["elev"], stroke=t["border"])); kk.append(ellipse("Thumb dot", tx - 5, ty - 3, 10, 10, fill=t["accent"]))
    for lab, fx in [("−180°", 0), ("0°", 0.5), ("+180°", 1)]:
        tw = twidth(lab, 10, MONO); kk.append(text(lab, ix + iw * fx - (0 if fx == 0 else tw if fx == 1 else tw / 2), ty + 14, 10, t["text2"], family=MONO))
    yy = ty + 32
    a, _ = field(th, ix, yy, 104, "Ángulo", "90 °", mono=True, focus=True); b, dh = field(th, ix + 114, yy, 116, "Radio R", WALLV["R"] + " m", mono=True); kk += a + b
    kk.append(frame("IconButton/Invertir concavidad (⇄)", ix + 240, yy + 20, 40, 32, stroke=t["border"], r=6, children=[icon("Flip", ix + 250, yy + 26, 20, t["text"])]))
    kk.append(text("⇄", ix + 252, yy + 2, 11, t["text2"], 600, name="Etiqueta invertir"))
    yy += dh; cx_ = ix
    for lab in ["0°", "30°", "60°", "90°", "180°"]:
        ch, cw = chip(th, cx_, yy, lab, on=lab == "90°"); kk.append(ch); cx_ += cw + 6
    yy += 42; kk.append(rect("Divider", x, yy, w, 1, fill=t["border"]))
    yy += 12; kk += section_label(th, ix, yy, "TAMAÑO DE PARED", iw, collapse=False)
    yy += 24; kk.append(text("Grosor", ix, yy + 6, 12, t["text"], 600))
    fb = frame("TextBox/Grosor libre (cm)", ix + iw - 96, yy, 96, 30, fill=t["surface"], stroke=t["border"], r=4)
    fb["children"] += [text("15", ix + iw - 86, yy + 7, 12, t["text"], family=MONO), text("cm", ix + iw - 32, yy + 7, 12, t["text2"])]; kk.append(fb)
    yy += 38
    presets = [(8, "Cristal", "gls"), (10, "Tabique", "tab"), (15, "Estándar", "std"), (25, "Estructural", "str"), (35, "Exterior", "ext")]
    for cm, lab, key in presets:
        sel = cm == 15
        r_ = frame(f"Preset grosor · {cm} cm {lab}" + (" (activo)" if sel else ""), ix, yy, iw, 30, fill=t["accent"] if sel else None, fop=0.10 if sel else None,
                   stroke=t["accent"] if sel else t["border"], r=6); rk = r_["children"]
        h = cm * CM * 1.6
        if key == "gls":
            rk.append(rect("Muestra cristal", ix + 12, yy + 15 - h / 2, 52, 1.2, fill=t["text"])); rk.append(rect("Muestra cristal", ix + 12, yy + 15 + h / 2 - 1.2, 52, 1.2, fill=t["text"]))
        else: rk.append(rect(f"Muestra {cm} cm", ix + 12, yy + 15 - h / 2, 52, h, fill=t["text"]))
        rk.append(text(f"{cm} cm", ix + 78, yy + 7, 12, t["text"], 700, MONO)); rk.append(text(lab, ix + 132, yy + 7, 12, t["text"] if sel else t["text2"]))
        if sel: rk.append(glyph(G["check"], ix + iw - 26, yy + 9, 12, t["accent"], "Glyph activo"))
        kk.append(r_); yy += 34
    yy += 6
    a, _ = field(th, ix, yy, 132, "Longitud (arco)", WALLV["L"] + " m", mono=True); b, dh = field(th, ix + 148, yy, 132, "Altura", "2,80 m", mono=True); kk += a + b
    yy += dh - 6; kk.append(icon("Scale", ix, yy, 12, t["accent"])); kk.append(text("Vinculada a la escala · Reescalar plano", ix + 18, yy - 2, 11, t["accent"], 600))
    yy += 24; kk.append(rect("Divider", x, yy, w, 1, fill=t["border"]))
    yy += 12; kk += section_label(th, ix, yy, "TIPO / ESTILO VISUAL", iw, collapse=False)
    yy += 24
    for lab, on, key in [("Muro macizo", False, "str"), ("Tabique ligero", True, "std"), ("Acristalado / Mampara", False, "gls")]:
        kk += radio(th, ix, yy, lab, on)
        if key == "gls":
            kk.append(rect("Muestra", ix + iw - 52, yy + 6, 52, 1.2, fill=t["text2"])); kk.append(rect("Muestra", ix + iw - 52, yy + 11, 52, 1.2, fill=t["text2"]))
        else: kk.append(rect("Muestra", ix + iw - 52, yy + 9 - (3 if key == "str" else 1.5), 52, 6 if key == "str" else 3, fill=t["text2"], fop=1 if key == "str" else 0.7))
        yy += 26
    yy += 8; kk.append(rect("Divider", x, yy, w, 1, fill=t["border"]))
    yy += 12; kk += section_label(th, ix, yy, "ACCIONES", iw, collapse=False)
    yy += 24
    kk.append(btn12(th, ix, yy, 136, "Convertir a recta", ic="ToolWall")); kk.append(btn12(th, ix + 144, yy, 136, "Dividir pared", ic=G["cut"] if "cut" in G else "ToolArc"))
    kk.append(btn12(th, ix, yy + 38, 136, "Duplicar estilo", ic=G["copy"])); kk.append(btn12(th, ix + 144, yy + 38, 136, "Eliminar segmento", danger=True, ic=G["dele"]))
    yy += 84; kk.append(text("C curva · W recta · Mayús pasos 15° · Alt sin snap", ix, yy, 11, t["text2"], w=iw))
    k.append(c)

def legend(th, k, x, y):
    t = T[th]; w, h = 214, 196
    c = frame("Leyenda · Grosores de pared", x, y, w, h, fill=t["elev"], stroke=t["border"], r=8, effects=shadow(t["shadow"], 2, 8)); kk = c["children"]
    kk.append(text("GROSORES DE PARED", x + 14, y + 12, 11, t["text2"], 700))
    for i, (cm, lab, key) in enumerate([(35, "Muro exterior", "ext"), (25, "Estructural", "str"), (15, "Estándar", "std"), (10, "Tabique", "tab"), (8, "Mampara / cristal", "gls")]):
        yy = y + 40 + i * 26; hh = cm * CM
        if key == "gls":
            kk.append(rect("Muestra cristal", x + 14, yy + 6, 44, 1, fill=PC[th]["wall"])); kk.append(rect("Muestra cristal", x + 14, yy + 6 + hh - 1, 44, 1, fill=PC[th]["wall"]))
        else: kk.append(rect(f"Muestra {cm} cm", x + 14, yy + 8 - hh / 2 + 2, 44, hh, fill=PC[th]["wall"]))
        kk.append(text(f"{cm} cm", x + 68, yy + 2, 11, t["text"], 700, MONO)); kk.append(text(lab, x + 112, yy + 2, 11, t["text2"]))
    kk.append(rect("Escala 1 m", x + 14, y + h - 22, 26, 3, fill=t["text"])); kk.append(text("1 m · escala 1:50", x + 48, y + h - 28, 10, t["text2"], family=MONO))
    k.append(c)

def callout(th, k, wp, px, py, s, side="right"):
    t = T[th]; w = twidth(s, 10, SEG, 700) + 14
    ex = px if side == "right" else px + w
    k.append(solid([wp, (ex, py + 10)], t["text2"], 1, "Guía de cota"))
    k.append(ellipse("Punto de cota", wp[0] - 2.5, wp[1] - 2.5, 5, 5, fill=t["text"]))
    tag(th, k, px, py, s, fs=10, name=f"Cota de pared · {s}")

# ---------------------------------------------------------------- pantallas
def screen(th, key, X, Y):
    t = T[th]; p = PC[th]; sid = SIDS[(th, key)]
    links = {"theme": SIDS[(other(th), key)]}
    s = ui.shell(th, X, Y, SH, "locales", sid, links, f"{'Light' if th == 'light' else 'Dark'} / {'L' if th == 'light' else 'D'}{CODE[key]} {TITLES[key]}")
    k = s["children"]
    header(th, k, X, Y, links)
    ed, wl = SIDS[(th, "ed")], SIDS[(th, "wall")]
    if key == "ed":
        cx0 = lib_panel(th, k, X, Y, link=wl)
        cy1 = Y + 820
    else:
        cx0 = lib_panel(th, k, X, Y, collapsed=True, link=ed)
        cy1 = Y + 1040
    cx1 = X + 1572; cy0 = Y + 152; cw, ch = cx1 - cx0, cy1 - cy0
    cv = frame("Lienzo arquitectónico", cx0, cy0, cw, ch, fill=p["bg"], clip=True); ck = cv["children"]
    gx = cx0
    while gx < cx1: ck.append(rect("Rejilla", gx, cy0, 1, ch, fill=p["grid"], fop=0.45)); gx += 26
    gy = cy0
    while gy < cy1: ck.append(rect("Rejilla", cx0, gy, cw, 1, fill=p["grid"], fop=0.45)); gy += 26
    if key == "ed":
        R = 230; Z = 1.0; pcx = cx0 + cw / 2 + 40; pcy = cy0 + 268
    else:
        Z = 2.4; R = 230 * Z; pcx = cx0 + 832; pcy = cy0 + 712
    axes(th, ck, pcx, pcy, R, cx0, cy0, cx1, cy1, Z, skip_r=key == "ed")
    l34 = key != "ed"
    g = plan(th, ck, pcx, pcy, R, Z, l34)
    # equipos y conexiones
    P = lambda r, a: pt(pcx, pcy, R * r, a)
    rk02 = (g["cl"] - 20 * Z, pcy - 20 * Z); rk01 = (rk02[0], pcy + 14 * Z); sw02 = (g["cl"] - 52 * Z, pcy - 2 * Z)
    O_ = [("A/01", 0.92, 112), ("A/02", 0.92, 133), ("A/03", 0.62, 130), ("A/04", 0.92, 159), ("A/05", 0.92, 185),
          ("A/06", 0.92, 211), ("A/07", 0.60, 209), ("A/08", 0.92, 243)]
    D_ = [("AP01", "AccessPoint", 0.68, 146), ("AP02", "AccessPoint", 0.62, 228), ("CAM02", "IpCamera", 0.93, 266)]
    hide = (lambda a: 206 <= a <= 238) if l34 else (lambda a: False)
    outs = [(n, P(r, a)) for n, r, a in O_ if not hide(a)]
    devs = [(n, kd, P(r, a)) for n, kd, r, a in D_ if not hide(a)]
    devs += [("CAM01", "IpCamera", (g["bx"] - 24 * Z, g["wing_b"] - 44 * Z)), ("AP03", "AccessPoint", (pcx + 20 * Z, pcy - R * 0.48))]
    for nm, q in outs + [(d[0], d[2]) for d in devs]:
        if nm in ("A/03", "AP01"): continue
        ck.append(dashed([rk02, q], p["conn"], 1, 4, 3, f"Conexión · RK02 → {nm}", op=0.35 if l34 else 0.85))
    a03 = dict(outs)["A/03"]; ap01 = devs[0][2]
    ck.append(solid([sw02, a03, ap01], p["sel"], 2.5, "Conexión seleccionada · SW02/13 → A/03 → AP01/01 (sincronizada con la tabla)"))
    for nm, q in outs: outlet(th, ck, q[0], q[1], nm, sel=nm == "A/03")
    for nm, kind, q in devs: devpin(th, ck, q[0], q[1], kind, nm, sel=nm == "AP01")
    devpin(th, ck, rk02[0], rk02[1], "Rack", "RK02", green=True)
    devpin(th, ck, rk01[0], rk01[1], "Rack", "RK01", green=True)
    devpin(th, ck, sw02[0], sw02[1], "Switch", "SW02", sel=True)
    # chips de lienzo
    sv = frame("Pill · Guardado", cx1 - 118, cy0 + 14, 104, 28, fill=t["elev"], stroke=t["up"], r=14)
    sv["children"] += [glyph(G["check"], cx1 - 104, cy0 + 22, 11, t["up"]), text("Guardado", cx1 - 86, cy0 + 19, 12, t["up"], 600)]; ck.append(sv)
    zw = tag(th, ck, cx0 + 92, cy1 - 36, f"{int(Z*100)} %", color=t["text2"], fs=10, mono=True)
    tag(th, ck, (cx0 + 92 + zw + 8) if l34 else cx0 + 92, (cy1 - 36) if l34 else cy0 + 16, "Plano CAD · opacidad 50 % · contraste 100 %", color=t["text2"], fs=10, bold=False)
    toolbar(th, ck, cx0 + 14, cy0 + 50, "arc" if l34 else "sel", {"arc": wl, "sel": ed})
    if not l34:
        legend(th, ck, cx1 - 230, cy0 + 56)
        L0 = cx0 + 92
        callout(th, ck, pt(g["pod"][0], g["pod"][1], 22, 150), L0, pcy - 196, "Pod curvo 180° · 10 cm", "left")
        callout(th, ck, P(0.985, 205), L0, pcy - 136, "Muro exterior curvo · 35 cm", "left")
        callout(th, ck, P(0.56, 192), L0, pcy - 76, "Mampara acristalada · 8 cm", "left")
        callout(th, ck, P(0.44, 176), L0, pcy - 16, "Estructural curvo · 25 cm", "left")
        callout(th, ck, P(0.66, 154), L0, pcy + 44, "Tabique recto · 15 cm", "left")
        callout(th, ck, P(0.80, 122), L0, pcy + 104, "Tabique recto · 10 cm", "left")
        callout(th, ck, pt(g["rc"][0], g["rc"][1], 60, 315), pcx + 104, g["wing_b"] - 70, "Partición curva 90° · 15 cm")
        callout(th, ck, (g["bx"], pcy + 160), pcx + 104, pcy + 150, "Estructural recto · 25 cm")
    else:
        wall_tool(th, ck, P, pcx, pcy, R, Z, cx0, cy0, cx1, cy1)
    k.append(cv)
    if key == "ed": dock(th, k, cx0, cy1, cx1 - cx0, SH - 820)
    else: dock(th, k, cx0, cy1, cx1 - cx0, 40, collapsed=True)
    right_strip(th, k, X + 1572, Y + 112, "AJUSTES DE PLANTA" if key == "ed" else "PROPIEDADES DE PARED")
    (floor_settings if key == "ed" else wall_props)(th, k, X, Y)
    return s

def wall_tool(th, ck, P, pcx, pcy, R, Z, cx0, cy0, cx1, cy1):
    t = T[th]; p = PC[th]; ac = t["accent"]
    p1 = P(0.76, 207); p2 = P(0.76, 237)
    sweep = 90.0; chord = math.dist(p1, p2); rr = chord / (2 * math.sin(math.radians(sweep / 2)))
    mx, my = (p1[0] + p2[0]) / 2, (p1[1] + p2[1]) / 2
    ux, uy = (p2[0] - p1[0]) / chord, (p2[1] - p1[1]) / chord
    nx, ny = uy, -ux                                                # normal (hacia el exterior)
    if (mx + nx - pcx) ** 2 + (my + ny - pcy) ** 2 < (mx - pcx) ** 2 + (my - pcy) ** 2: nx, ny = -nx, -ny
    dcen = rr * math.cos(math.radians(sweep / 2))
    O = (mx - nx * dcen, my - ny * dcen)                            # centro del arco (lado interior)
    a1 = math.degrees(math.atan2(p1[1] - O[1], p1[0] - O[0])); a2 = math.degrees(math.atan2(p2[1] - O[1], p2[0] - O[0]))
    am = math.degrees(math.atan2(ny, nx))
    def norm(a):
        while a < am - 180: a += 360
        while a > am + 180: a -= 360
        return a
    a1, a2 = sorted([norm(a1), norm(a2)])
    H = pt(O[0], O[1], rr, am)
    pxm = 26 * Z                                                     # px por metro en el zoom actual
    # guía circular y radio
    ck.append(dashed(arcpts(O[0], O[1], rr, 0, 360, 3), ac, 1, 4, 5, "Guía · circunferencia del arco", op=0.45))
    ck.append(dashed([O, H], ac, 1.2, 5, 4, "Guía · radio R"))
    ck.append(solid([(O[0] - 6, O[1]), (O[0] + 6, O[1])], ac, 1.5, "Centro del arco")); ck.append(solid([(O[0], O[1] - 6), (O[0], O[1] + 6)], ac, 1.5, "Centro del arco"))
    ck.append(solid(arcpts(O[0], O[1], 26, a1, a2), ac, 1.5, "Indicador de ángulo"))
    # pared seleccionada
    w = TH["std"] * CM * Z
    o = arcpts(O[0], O[1], rr + w / 2 + 5, a1, a2); i = arcpts(O[0], O[1], rr - w / 2 - 5, a2, a1)
    ck.append(poly(o + i, ac, "Halo de selección", fop=0.18))
    o = arcpts(O[0], O[1], rr + w / 2, a1, a2); i = arcpts(O[0], O[1], rr - w / 2, a2, a1)
    ck.append(poly(o + i, ac, f"Pared curva seleccionada · 15 cm · 90° (W-27-014)"))
    ck.append(dashed([p1, p2], t["text2"], 1, 4, 4, "Guía · cuerda P1–P2"))
    ck.append(dashed([(mx, my), H], ac, 1.2, 3, 3, "Guía · flecha (tirador → cuerda)"))
    def fmt(v): return f"{v:.2f}".replace(".", ",")
    rm = rr / pxm; L = rr * math.radians(sweep) / pxm
    WALLV.update(R=fmt(rm), L=fmt(L))
    def place(q, ang, dist, s, **kw):
        fs = kw.get("fs", 10); w_ = twidth(s, fs, MONO if kw.get("mono") else SEG, 700) + 14; h_ = fs + 10
        c = pt(q[0], q[1], dist, ang); ca = math.cos(math.radians(ang)); sa = math.sin(math.radians(ang))
        x = c[0] - (w_ if ca < -0.35 else w_ / 2 if ca <= 0.35 else 0); y = c[1] - (h_ if sa < -0.35 else h_ / 2 if sa <= 0.35 else 0)
        tag(th, ck, x, y, s, **kw); return x, y
    for q, a, lab in [(p1, a1, "Snap · pared"), (p2, a2, "Snap · vértice")]:
        ck.append(dashed(arcpts(q[0], q[1], 14, 0, 360, 2), ac, 1.2, 3, 3, "Imán de snap"))
        x, y = place(q, a, 26, "     " + lab, color=ac, fs=10)
        ck.append(icon("Magnet", x + 7, y + 4, 12, ac, "Icono imán"))
    for q, a, lab in [(p1, a1, "P1"), (p2, a2, "P2")]:
        ck.append(rect(f"Nodo extremo {lab}", q[0] - 6, q[1] - 6, 12, 12, fill=t["surface"], stroke=ac, sw=2.5, r=2))
        place(q, a + 180, 16, lab, fill=ac, fs=10)
    ck.append(ellipse("Tirador central de curvatura", H[0] - 9, H[1] - 9, 18, 18, fill=ac, stroke=t["surface"], sw=3, salign="OUTSIDE", effects=shadow(t["shadow"], 2, 6)))
    place(((O[0] + H[0]) / 2, (O[1] + H[1]) / 2), am + 90, 10, f"R {fmt(rm)} m", color=ac, fs=11, mono=True)
    place(O, am + 180, 14, "90°", color=ac, fs=11, mono=True)
    place(H, am, 26, f"Arco {fmt(L)} m", color=ac, fs=11, mono=True)
    place(pt(O[0], O[1], rr, (a2 + am) / 2), (a2 + am) / 2, 18, "15 cm", color=t["text"], fs=10, mono=True)
    # cursor + tooltip
    cxr, cyr = H[0] + 10, H[1] + 8
    ck.append(poly([(cxr, cyr), (cxr, cyr + 18), (cxr + 5, cyr + 14), (cxr + 9, cyr + 21), (cxr + 12, cyr + 19), (cxr + 8, cyr + 12), (cxr + 14, cyr + 12)], t["surface"], "Cursor (borde)"))
    ck.append(poly([(cxr + 1.5, cyr + 3), (cxr + 1.5, cyr + 14.5), (cxr + 5, cyr + 11.5), (cxr + 9, cyr + 18.5), (cxr + 10.5, cyr + 17.6), (cxr + 6.6, cyr + 10.8), (cxr + 11, cyr + 10.8)], t["text"], "Cursor"))
    cxr -= 0; tt = frame("Tooltip · curvatura en vivo", cxr - 262, cyr + 28, 252, 46, fill=t["text"], r=6, effects=shadow(t["shadow"], 2, 8))
    tt["children"] += [text(f"Curvatura 90° · R {fmt(rm)} m · Arco {fmt(L)} m", cxr - 252, cyr + 34, 11, t["canvas"], 600),
                       text("Mayús: pasos de 15° · Alt: sin snap", cxr - 252, cyr + 52, 11, t["canvas"], op=0.75)]
    ck.append(tt)
    # banner de instrucciones
    msg = "Pared curva — clic P1 · clic P2 · arrastra el tirador central para curvar · Mayús = pasos de 15° · Alt = sin snap · Esc = terminar"
    bw = twidth(msg, 12, SEG, 600) + 40; bx = cx0 + (cx1 - cx0 - bw) / 2 - 40
    bnr = frame("Banner · modo Pared curva", bx, cy0 + 14, bw, 30, fill=t["elev"], stroke=ac, r=15, effects=shadow(t["shadow"], 2, 8))
    bnr["children"] += [ellipse("Punto modo", bx + 14, cy0 + 25, 8, 8, fill=ac), text(msg, bx + 30, cy0 + 21, 12, t["text"], 600)]; ck.append(bnr)
    # zoom de detalle (lupa + tarjeta comparativa)
    ck.append(circle_ring(H[0] - 6, (H[1] + my) / 2, 96, 1.5, t["text2"], "Lupa · zona de detalle", op=0.6))
    detail(th, ck, cx1 - 352, cy0 + 70, (H[0] + 90, (H[1] + my) / 2 - 10))

def detail(th, ck, x, y, anchor):
    t = T[th]; p = PC[th]; w, h = 330, 470
    ck.append(dashed([anchor, (x, y + 40)], t["text2"], 1, 4, 4, "Guía · zoom de detalle"))
    c = frame("Callout · Zoom de detalle (perfiles de grosor y grados de curvatura)", x, y, w, h, fill=t["elev"], stroke=t["border"], r=10, effects=shadow(t["shadow"], 4, 16)); k = c["children"]
    k.append(text("ZOOM DE DETALLE · ×3", x + 16, y + 14, 11, t["text2"], 700))
    k.append(text("Perfiles de grosor", x + 16, y + 36, 13, t["text"], 600))
    for i, (cm, lab) in enumerate([(10, "Tabique"), (15, "Estándar"), (25, "Estructural"), (35, "Exterior")]):
        yy = y + 66 + i * 40; hh = cm * CM * 3; sel = cm == 15
        if sel: k.append(rect("Perfil activo", x + 10, yy - 4, w - 20, 36, fill=t["accent"], fop=0.10, r=6))
        k.append(rect(f"Perfil {cm} cm", x + 18, yy + 14 - hh / 2, 110, hh, fill=t["accent"] if sel else p["wall"]))
        k.append(text(f"{lab} {cm} cm", x + 144, yy + 6, 12, t["text"], 700 if sel else 400))
    k.append(rect("Divider", x + 16, y + 230, w - 32, 1, fill=t["border"]))
    k.append(text("Grados de curvatura (misma cuerda)", x + 16, y + 244, 13, t["text"], 600))
    cells = [(0, "0° Recta"), (30, "30° Suave"), (90, "90° Arco"), (180, "180° Semicírculo")]
    for i, (sw_, lab) in enumerate(cells):
        cxl = x + 16 + (i % 2) * 152; cyl = y + 274 + (i // 2) * 96
        k.append(rect("Celda", cxl, cyl, 146, 88, stroke=t["border"], r=6, fill=t["surface"]))
        a = (cxl + 33, cyl + 54); b = (cxl + 113, cyl + 54); chord = 80; on = sw_ == 90; col_ = t["accent"] if on else p["wall"]
        if sw_ == 0: k.append(poly(band([a, b], 5), col_, f"Muestra {lab}"))
        else:
            r_ = chord / (2 * math.sin(math.radians(sw_ / 2))); d = r_ * math.cos(math.radians(sw_ / 2))
            O = ((a[0] + b[0]) / 2, a[1] + d)
            a0 = math.degrees(math.atan2(a[1] - O[1], a[0] - O[0])); a1 = math.degrees(math.atan2(b[1] - O[1], b[0] - O[0]))
            if a1 < a0: a1 += 360
            o = arcpts(O[0], O[1], r_ + 2.5, a0, a1, 1); ii = arcpts(O[0], O[1], r_ - 2.5, a1, a0, 1)
            k.append(poly(o + ii, col_, f"Muestra {lab}"))
        k.append(dashed([a, b], t["text2"], 0.8, 3, 3, "Cuerda"))
        for q in (a, b): k.append(rect("Nodo", q[0] - 3, q[1] - 3, 6, 6, fill=t["surface"], stroke=col_, sw=1.5))
        k.append(text(lab, cxl + 8, cyl + 66, 11, t["accent"] if on else t["text"], 700 if on else 400))
    ck.append(c)

# ---------------------------------------------------------------- página
def page():
    kids = []
    for row, th in enumerate(["light", "dark"]):
        for col_, key in enumerate(["ed", "wall"]):
            X = col_ * (SW + GAPX); Y = row * (SH + GAPY)
            code = f"{'L' if th == 'light' else 'D'}{CODE[key]}"
            kids.append(text(f"{code} · {TITLES[key]}", X, Y - 60, 28, "#13151A", 700, name="Etiqueta pantalla"))
            kids.append(screen(th, key, X, Y))
        # flecha L33 → L34
        X = SW; Y = row * (SH + GAPY) + 300
        kids.extend(connector([(X, Y), (X + GAPX, Y)], T[th]["accent"], "Pared curva (A)", (X + 14, Y - 44), T[th]["accent"], T[th]["canvas"], th=4, fs=16, s=18))
        kids.extend(connector([(X + GAPX, Y + 120), (X, Y + 120)], T[th]["text2"], "Esc / Seleccionar", (X + 14, Y + 132), T[th]["text2"], T[th]["canvas"], th=3, fs=14, s=16))
    title = text("Editor de Planos v2 — Paredes curvas y tamaños (propuesta para aprobación del dueño)", 0, -200, 44, "#13151A", 700, name="Título página")
    sub = text("Fila superior: tema Claro (L33, L34) · Fila inferior: tema Oscuro (D33, D34) · Fluent 2 / tokens Rp* · 1920 × 1080 · paneles colapsables (librería, ajustes/propiedades, equipos y conexiones)", 0, -136, 18, "#5C6470", w=3800, name="Subtítulo página")
    W_ = 2 * SW + GAPX; H_ = 2 * SH + GAPY
    sec = node("SECTION", "Editor de Planos v2 · Paredes curvas y tamaños", -160, -280, W_ + 320, H_ + 400, fill="#E3E6EB", children=[title, sub] + kids)
    return {"id": "0:33", "type": "CANVAS", "name": "05 · Editor de Planos v2 — Paredes Curvas y Tamaños", "backgroundColor": col("#C9CED6"), "children": [sec],
            "flowStartingPoints": [{"nodeId": SIDS[("light", "ed")], "name": "Light – Editor de Planos v2"}, {"nodeId": SIDS[("dark", "ed")], "name": "Dark – Editor de Planos v2"}]}

if __name__ == "__main__":
    out = sys.argv[1] if len(sys.argv) > 1 else "EditorPlanosV2.json"
    doc = {"name": "RackPulse · Editor de Planos v2", "document": {"id": "0:0", "type": "DOCUMENT", "children": [page()]}}
    json.dump(doc, open(out, "w", encoding="utf-8"), ensure_ascii=False)
    print("ok", out)
