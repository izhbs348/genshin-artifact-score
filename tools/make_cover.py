"""Generate the short-video cover for the Genshin artifact score assistant.

Design canvas is 1920x1080 (16:9) and rendered at 2x for clean edges, then
downsampled to the final deliverable.
"""
from PIL import Image, ImageDraw, ImageFont, ImageFilter
import numpy as np
import os
import math

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT_DOCS = os.path.join(ROOT, "docs")
OUT_WORK = os.path.join(ROOT, "analysis", "cover-work")
os.makedirs(OUT_WORK, exist_ok=True)

S = 2
W, H = 1920, 1080
CW, CH = W * S, H * S

FONT_SANS = r"C:\Windows\Fonts\NotoSansSC-VF.ttf"
FONT_SERIF = r"C:\Windows\Fonts\NotoSerifSC-VF.ttf"
FONT_NUM = r"C:\Windows\Fonts\bahnschrift.ttf"

CREAM = (255, 245, 226)
CREAM_DIM = (216, 228, 243)
GOLD_TOP = (255, 236, 181)
GOLD_BOT = (231, 172, 83)
GOLD = (242, 201, 123)
GOLD_DEEP = (186, 128, 55)
NAVY = (6, 15, 29)


def px(v):
    return int(round(v * S))


def sans(size, weight=700, tracking=0):
    f = ImageFont.truetype(FONT_SANS, px(size))
    try:
        f.set_variation_by_axes([weight])
    except Exception:
        pass
    return f


def serif(size, weight=900):
    f = ImageFont.truetype(FONT_SERIF, px(size))
    try:
        f.set_variation_by_axes([weight])
    except Exception:
        pass
    return f


def bahn(size, weight=700, width=100):
    f = ImageFont.truetype(FONT_NUM, px(size))
    try:
        f.set_variation_by_axes([weight, width])
    except Exception:
        pass
    return f


def text_width(font, text, tracking=0):
    if tracking == 0:
        return font.getlength(text)
    return sum(font.getlength(ch) for ch in text) + tracking * S * (len(text) - 1)


def draw_tracked(layer, xy, text, font, fill, tracking=0, stroke_width=0, stroke_fill=None):
    d = ImageDraw.Draw(layer)
    x, y = xy
    if tracking == 0:
        d.text((x, y), text, font=font, fill=fill, stroke_width=stroke_width, stroke_fill=stroke_fill)
        return
    for ch in text:
        d.text((x, y), ch, font=font, fill=fill, stroke_width=stroke_width, stroke_fill=stroke_fill)
        x += font.getlength(ch) + tracking * S


def rounded_mask(size, box, radius):
    m = Image.new("L", size, 0)
    ImageDraw.Draw(m).rounded_rectangle(box, radius=radius, fill=255)
    return m


def add_shadow(base, mask, offset=(0, 8), blur=18, color=(0, 0, 0), opacity=190):
    sh = Image.new("RGBA", base.size, (0, 0, 0, 0))
    solid = Image.new("RGBA", base.size, color + (0,))
    solid.putalpha(mask)
    sh.paste(solid, (px(offset[0]), px(offset[1])))
    sh = sh.filter(ImageFilter.GaussianBlur(px(blur)))
    # scale alpha by opacity
    a = sh.getchannel("A").point(lambda v: int(v * opacity / 255))
    sh.putalpha(a)
    return Image.alpha_composite(base, sh)


def add_gradient_text(base, text, font, x, y, top, bottom, tracking=0,
                      shadow=(0, 8), shadow_blur=18, shadow_opacity=190,
                      glow=None, glow_blur=22, glow_opacity=120,
                      stroke=0, stroke_color=(8, 16, 30)):
    """Draw text with a vertical gradient + optional shadow/glow."""
    mask_layer = Image.new("L", base.size, 0)
    if tracking == 0:
        ImageDraw.Draw(mask_layer).text(
            (px(x), px(y)), text, font=font, fill=255,
            stroke_width=px(stroke) if stroke else 0, stroke_fill=255)
    else:
        draw = ImageDraw.Draw(mask_layer)
        cur = px(x)
        for ch in text:
            draw.text((cur, px(y)), ch, font=font, fill=255,
                      stroke_width=px(stroke) if stroke else 0, stroke_fill=255)
            cur += font.getlength(ch) + tracking * S
    bbox = mask_layer.getbbox()
    if not bbox:
        return base
    x0, y0, x1, y1 = bbox
    crop_mask = mask_layer.crop(bbox)

    if glow:
        gm = Image.new("L", base.size, 0)
        gm.paste(mask_layer, (0, 0))
        gm = gm.filter(ImageFilter.GaussianBlur(px(glow_blur)))
        gm = gm.point(lambda v: int(v * glow_opacity / 255))
        gl = Image.new("RGBA", base.size, glow + (0,))
        gl.putalpha(gm)
        base = Image.alpha_composite(base, gl)

    if shadow:
        sm = Image.new("L", base.size, 0)
        sm.paste(mask_layer, (px(shadow[0]), px(shadow[1])))
        sm = sm.filter(ImageFilter.GaussianBlur(px(shadow_blur)))
        sm = sm.point(lambda v: int(v * shadow_opacity / 255))
        sl = Image.new("RGBA", base.size, (0, 0, 0, 0))
        sl.putalpha(sm)
        base = Image.alpha_composite(base, sl)

    # vertical gradient fill, clipped by glyph mask
    h = crop_mask.height
    grad = np.zeros((h, crop_mask.width, 4), dtype=np.uint8)
    t = np.linspace(0, 1, h)[:, None]
    for i in range(3):
        grad[:, :, i] = (top[i] + (bottom[i] - top[i]) * t).astype(np.uint8)
    grad[:, :, 3] = 255
    grad_img = Image.fromarray(grad, "RGBA")
    grad_img.putalpha(crop_mask)
    base.alpha_composite(grad_img, (x0, y0))
    return base


def pill(base, x, y, text, font, fg, bg, border=None, pad_x=20, pad_y=12,
         radius=16, shadow=True, tracking=0, border_width=1.5):
    w = int(math.ceil((text_width(font, text, tracking) + px(pad_x) * 2) / S))
    h = int(math.ceil((font.size + px(pad_y) * 0 + 12) / S))
    # measure actual bounds for tighter height
    tmp = Image.new("L", (10, 10))
    d = ImageDraw.Draw(tmp)
    bbox = d.textbbox((0, 0), text, font=font)
    th = (bbox[3] - bbox[1]) / S
    h = int(math.ceil(th + pad_y * 2))
    box = (px(x), px(y), px(x + w), px(y + h))
    mask = Image.new("L", base.size, 0)
    ImageDraw.Draw(mask).rounded_rectangle(box, radius=px(radius), fill=255)
    if shadow:
        base = add_shadow(base, mask, offset=(0, 4), blur=9, opacity=130)
    layer = Image.new("RGBA", base.size, (0, 0, 0, 0))
    d = ImageDraw.Draw(layer)
    d.rounded_rectangle(box, radius=px(radius), fill=bg)
    if border:
        d.rounded_rectangle(box, radius=px(radius), outline=border, width=max(1, px(border_width)))
    # vertically center by actual ink bbox
    ty = box[1] + (box[3] - box[1] - (bbox[3] - bbox[1])) / 2 - bbox[1]
    draw_tracked(layer, (box[0] + px(pad_x), ty), text, font, fg, tracking=tracking)
    base = Image.alpha_composite(base, layer)
    return base, w, h


def sparkle(layer, cx, cy, size, color=(255, 227, 160, 235), blur=0):
    d = ImageDraw.Draw(layer)
    cx, cy, r = px(cx), px(cy), px(size)
    # four-point star
    pts = []
    for i in range(8):
        ang = math.pi / 4 * i - math.pi / 2
        rr = r if i % 2 == 0 else r * 0.28
        pts.append((cx + math.cos(ang) * rr, cy + math.sin(ang) * rr))
    d.polygon(pts, fill=color)
    # center dot
    d.ellipse((cx - r * 0.14, cy - r * 0.14, cx + r * 0.14, cy + r * 0.14), fill=(255, 248, 225, 255))


def make_background():
    src = Image.open(os.path.join(ROOT, "docs", "screenshot-character.png")).convert("RGB")
    # crop source to 16:9, mild zoom to make the floating card larger while keeping the character + title
    crop = (100, 20, 2559, 1403)  # 2459 x 1383; keeps the full top bar, drops the UID strip
    bg = src.crop(crop).resize((CW, CH), Image.LANCZOS).convert("RGBA")

    # overall cool grade
    grade = Image.new("RGBA", (CW, CH), (4, 11, 23, 255))
    a = np.zeros((CH, CW), dtype=np.float32)
    x = np.arange(CW, dtype=np.float32) / S
    # strong navy from left, fading out before the character's face
    left = np.interp(x, [0, 660, 760, 870, 1040, 1260], [242, 236, 176, 82, 18, 0])
    a = np.maximum(a, left[None, :])
    # darken top slightly and bottom for typography
    y = np.arange(CH, dtype=np.float32) / S
    top = np.interp(y, [0, 150, 260], [150, 80, 0])[:, None]
    bot = np.interp(y, [860, 980, 1080], [0, 95, 190])[:, None]
    a = np.maximum(a, np.maximum(top, bot))
    a = np.clip(a, 0, 242).astype(np.uint8)
    grade.putalpha(Image.fromarray(a, "L"))
    bg = Image.alpha_composite(bg, grade)

    # warm glow behind the left title
    glow = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    gd = ImageDraw.Draw(glow)
    gd.ellipse((px(40), px(380), px(820), px(850)), fill=(238, 171, 74, 34))
    glow = glow.filter(ImageFilter.GaussianBlur(px(90)))
    bg = Image.alpha_composite(bg, glow)

    # cool glow at center to lift the character a little
    glow2 = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    ImageDraw.Draw(glow2).ellipse((px(800), px(120), px(1450), px(900)), fill=(72, 164, 224, 22))
    glow2 = glow2.filter(ImageFilter.GaussianBlur(px(100)))
    bg = Image.alpha_composite(bg, glow2)
    return bg


def card_rect_from_source(src_rect):
    p = (100, 20, 2559, 1403)
    sx = W / (p[2] - p[0])
    sy = H / (p[3] - p[1])
    x, y, w, h = src_rect
    return (int(round((x - p[0]) * sx)), int(round((y - p[1]) * sy)),
            int(round(w * sx)), int(round(h * sy)))


def make_horizontal():
    base = make_background()

    # --- brand row ---
    logo = Image.open(os.path.join(ROOT, "src", "ArtifactScore", "Assets", "app-logo.png")).convert("RGBA")
    logo = logo.resize((px(78), px(78)), Image.LANCZOS)
    # logo glow
    lmask = logo.getchannel("A")
    lglow = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    lglow.paste(Image.new("RGBA", logo.size, (255, 213, 132, 90)), (px(82), px(70)), lmask)
    lglow = lglow.filter(ImageFilter.GaussianBlur(px(18)))
    base = Image.alpha_composite(base, lglow)
    base.alpha_composite(logo, (px(82), px(70)))

    brand_font = sans(36, 800)
    brand_layer = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    draw_tracked(brand_layer, (px(178), px(84)), "原神圣遗物评分助手", brand_font, CREAM + (255,))
    base = Image.alpha_composite(base, brand_layer)

    # small "真机实测" pill after brand
    bw = text_width(brand_font, "原神圣遗物评分助手") / S
    base, _, _ = pill(base, 178 + bw + 22, 86, "真机实测", sans(21, 700), (33, 25, 12, 255),
                      (247, 211, 140, 255), border=None, pad_x=14, pad_y=8, radius=12, shadow=False)

    # --- eyebrow ---
    ey_font = sans(30, 700)
    ey = "原神圣遗物 · 全屏实时评分"
    ey_x, ey_y = 86, 200
    d = ImageDraw.Draw(base)
    # gold diamond
    cx, cy, r = px(ey_x + 9), px(ey_y + 22), px(9)
    d.polygon([(cx, cy - r), (cx + r, cy), (cx, cy + r), (cx - r, cy)], fill=(244, 206, 132, 255))
    elayer = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    draw_tracked(elayer, (px(ey_x + 30), px(ey_y)), ey, ey_font, (245, 213, 152, 255), tracking=2)
    base = Image.alpha_composite(base, elayer)

    # --- headline ---
    f1 = serif(172, 900)
    f2 = serif(196, 900)
    base = add_gradient_text(base, "圣遗物", f1, 80, 255, (255, 247, 230), (240, 225, 200),
                             shadow=(0, 10), shadow_blur=20, shadow_opacity=205,
                             stroke=3, glow=None)
    base = add_gradient_text(base, "自动算分", f2, 76, 435, (255, 242, 198), (230, 160, 62),
                             shadow=(0, 12), shadow_blur=24, shadow_opacity=225,
                             stroke=3, glow=(236, 174, 82), glow_blur=30, glow_opacity=110)

    # sparkles around title
    sp = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    sparkle(sp, 802, 322, 16, (255, 232, 172, 235))
    sparkle(sp, 862, 383, 9, (255, 232, 172, 200))
    sparkle(sp, 70, 648, 10, (255, 232, 172, 180))
    sparkle(sp, 853, 585, 12, (255, 232, 172, 210))
    base = Image.alpha_composite(base, sp)

    # --- subtitle ---
    sub_font = sans(47, 650)
    sub_x, sub_y = 88, 702
    t1 = "不用手算，打开角色页"
    t2 = "直接出分"
    w1 = text_width(sub_font, t1) / S
    s1 = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    draw_tracked(s1, (px(sub_x), px(sub_y)), t1, sub_font, (248, 239, 222, 255))
    draw_tracked(s1, (px(sub_x + w1 + 8), px(sub_y)), t2, sub_font, (255, 216, 143, 255))
    # shadow for subtitle
    sm = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    dsm = ImageDraw.Draw(sm)
    dsm.text((px(sub_x), px(sub_y + 4)), t1, font=sub_font, fill=(0, 0, 0, 190))
    dsm.text((px(sub_x + w1 + 8), px(sub_y + 4)), t2, font=sub_font, fill=(0, 0, 0, 190))
    sm = sm.filter(ImageFilter.GaussianBlur(px(8)))
    base = Image.alpha_composite(base, sm)
    base = Image.alpha_composite(base, s1)

    # --- chips ---
    chips = ["全屏透明悬浮", "10 项权重自由调", "换圣遗物秒切", "背包+角色页都行"]
    chip_font = sans(25, 650)
    cx0, cy0 = 88, 790
    gap = 12
    for i, c in enumerate(chips):
        base, w, h = pill(base, cx0, cy0, c, chip_font, (255, 235, 199, 255),
                          (9, 22, 39, 205), border=(222, 177, 98, 210), pad_x=20, pad_y=13,
                          radius=14, shadow=True, border_width=1.2)
        cx0 += w + gap

    # --- bottom info ---
    foot_font = sans(26, 500)
    foot = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    fdx, fdy = 90, 928
    fd = ImageDraw.Draw(foot)
    fd.polygon([(px(fdx + 7), px(fdy + 15)), (px(fdx + 16), px(fdy + 6)),
                (px(fdx + 25), px(fdy + 15)), (px(fdx + 16), px(fdy + 24))], fill=(230, 183, 108, 230))
    draw_tracked(foot, (px(fdx + 36), px(fdy)), "解压即用 · 全程本地识别 · 不联网", foot_font, (191, 207, 228, 235))
    base = Image.alpha_composite(base, foot)

    # --- highlight the real floating card on the right ---
    card = card_rect_from_source((2321, 449, 206, 211))
    win = card_rect_from_source((2314, 442, 220, 225))
    cx, cy, cw, ch = card
    wx, wy, ww, wh = win

    # outer warm glow around the card
    glow = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    ImageDraw.Draw(glow).rounded_rectangle(
        (px(wx - 6), px(wy - 6), px(wx + ww + 6), px(wy + wh + 6)), radius=px(24),
        outline=(255, 204, 120, 220), width=px(8))
    glow = glow.filter(ImageFilter.GaussianBlur(px(16)))
    base = Image.alpha_composite(base, glow)

    # fine corner brackets around the card window
    br = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    bd = ImageDraw.Draw(br)
    pad = 8
    L = 26
    x0, y0, x1, y1 = wx - pad, wy - pad, wx + ww + pad, wy + wh + pad
    col = (255, 225, 164, 245)
    bw = px(3)
    for (cx0_, cy0_, dx, dy) in [(x0, y0, 1, 1), (x1, y0, -1, 1), (x0, y1, 1, -1), (x1, y1, -1, -1)]:
        bd.line((px(cx0_), px(cy0_), px(cx0_ + dx * L), px(cy0_)), fill=col, width=bw)
        bd.line((px(cx0_), px(cy0_), px(cx0_), px(cy0_ + dy * L)), fill=col, width=bw)
    base = Image.alpha_composite(base, br)

    # gold callout pill above the card with a little pointer
    pf = sans(25, 750)
    call_text = "实时悬浮评分"
    pw = int(math.ceil(text_width(pf, call_text) / S)) + 44
    px0 = min(W - 30 - pw, wx + ww - pw + 8)
    py0 = max(190, wy - 68)
    base, _, ph = pill(base, px0, py0, call_text, pf, (30, 23, 13, 255), (248, 212, 138, 255),
                       border=None, pad_x=22, pad_y=11, radius=14, shadow=True)
    tri = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    td = ImageDraw.Draw(tri)
    tcx = px(px0 + pw / 2)
    ty = px(py0 + ph)
    td.polygon([(tcx - px(11), ty - px(1)), (tcx + px(11), ty - px(1)), (tcx, ty + px(13))],
               fill=(248, 212, 138, 255))
    base = Image.alpha_composite(base, tri)

    # sparkles near the card
    sp2 = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    sparkle(sp2, wx - 28, wy + 26, 12, (255, 235, 180, 230))
    sparkle(sp2, wx + ww + 22, wy + wh - 34, 9, (255, 235, 180, 210))
    base = Image.alpha_composite(base, sp2)

    out = base.convert("RGB").resize((W, H), Image.LANCZOS)
    out_path = os.path.join(OUT_DOCS, "cover-short-video.png")
    out.save(out_path, "PNG", optimize=True)
    # small thumbnail for readability check
    out.resize((480, 270), Image.LANCZOS).save(os.path.join(OUT_WORK, "thumb-480.jpg"), quality=92)
    print("saved", out_path)
    return out


def make_vertical():
    """1080x1920 bonus variant for vertical short-video feeds."""
    global W, H, CW, CH
    W, H = 1080, 1920
    CW, CH = W * S, H * S

    # deep navy backdrop with soft gold / blue light
    yy = np.linspace(0, 1, CH)[:, None]
    topc = np.array([7, 15, 28], dtype=np.float32)
    botc = np.array([10, 27, 47], dtype=np.float32)
    arr = (topc[None, None, :] + (botc - topc)[None, None, :] * yy[:, :, None]).astype(np.uint8)
    arr = np.repeat(arr, CW, axis=1)
    base = Image.fromarray(arr, "RGB").convert("RGBA")

    g1 = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    ImageDraw.Draw(g1).ellipse((px(-180), px(300), px(760), px(1120)), fill=(236, 170, 76, 52))
    g1 = g1.filter(ImageFilter.GaussianBlur(px(110)))
    base = Image.alpha_composite(base, g1)
    g2 = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    ImageDraw.Draw(g2).ellipse((px(520), px(880), px(1320), px(1700)), fill=(64, 160, 224, 44))
    g2 = g2.filter(ImageFilter.GaussianBlur(px(120)))
    base = Image.alpha_composite(base, g2)

    # brand
    logo = Image.open(os.path.join(ROOT, "src", "ArtifactScore", "Assets", "app-logo.png")).convert("RGBA")
    logo = logo.resize((px(78), px(78)), Image.LANCZOS)
    lm = logo.getchannel("A")
    lglow = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    lglow.paste(Image.new("RGBA", logo.size, (255, 213, 132, 90)), (px(68), px(62)), lm)
    lglow = lglow.filter(ImageFilter.GaussianBlur(px(18)))
    base = Image.alpha_composite(base, lglow)
    base.alpha_composite(logo, (px(68), px(62)))
    brand_font = sans(36, 800)
    bl = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    draw_tracked(bl, (px(164), px(76)), "原神圣遗物评分助手", brand_font, CREAM + (255,))
    base = Image.alpha_composite(base, bl)
    bw = text_width(brand_font, "原神圣遗物评分助手") / S
    base, _, _ = pill(base, 164 + bw + 20, 78, "真机实测", sans(21, 700), (33, 25, 12, 255),
                      (247, 211, 140, 255), border=None, pad_x=14, pad_y=8, radius=12, shadow=False)

    # eyebrow
    ey_font = sans(30, 700)
    d = ImageDraw.Draw(base)
    cx, cy, r = px(75), px(214), px(9)
    d.polygon([(cx, cy - r), (cx + r, cy), (cx, cy + r), (cx - r, cy)], fill=(244, 206, 132, 255))
    el = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    draw_tracked(el, (px(98), px(192)), "原神圣遗物 · 全屏实时评分", ey_font, (245, 213, 152, 255), tracking=2)
    base = Image.alpha_composite(base, el)

    # headline
    f1 = serif(168, 900)
    f2 = serif(196, 900)
    base = add_gradient_text(base, "圣遗物", f1, 56, 252, (255, 247, 230), (240, 225, 200),
                             shadow=(0, 10), shadow_blur=20, shadow_opacity=205, stroke=3)
    base = add_gradient_text(base, "自动算分", f2, 52, 425, (255, 242, 198), (230, 160, 62),
                             shadow=(0, 12), shadow_blur=24, shadow_opacity=225, stroke=3,
                             glow=(236, 174, 82), glow_blur=30, glow_opacity=110)

    sp = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    sparkle(sp, 838, 322, 16, (255, 232, 172, 235))
    sparkle(sp, 894, 392, 9, (255, 232, 172, 200))
    sparkle(sp, 52, 664, 10, (255, 232, 172, 180))
    sparkle(sp, 912, 606, 12, (255, 232, 172, 210))
    base = Image.alpha_composite(base, sp)

    # subtitle
    sub_font = sans(46, 650)
    sx, sy = 66, 706
    t1, t2 = "不用手算，打开角色页", "直接出分"
    w1 = text_width(sub_font, t1) / S
    sm = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    dsm = ImageDraw.Draw(sm)
    dsm.text((px(sx), px(sy + 4)), t1, font=sub_font, fill=(0, 0, 0, 190))
    dsm.text((px(sx + w1 + 8), px(sy + 4)), t2, font=sub_font, fill=(0, 0, 0, 190))
    sm = sm.filter(ImageFilter.GaussianBlur(px(8)))
    base = Image.alpha_composite(base, sm)
    sl = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    draw_tracked(sl, (px(sx), px(sy)), t1, sub_font, (248, 239, 222, 255))
    draw_tracked(sl, (px(sx + w1 + 8), px(sy)), t2, sub_font, (255, 216, 143, 255))
    base = Image.alpha_composite(base, sl)

    # chips, two rows
    chip_font = sans(25, 650)
    rows = [["全屏透明悬浮", "10 项权重自由调"], ["换圣遗物秒切", "背包+角色页都行"]]
    cy0 = 796
    for row in rows:
        cx0 = 66
        for c in row:
            base, w, h = pill(base, cx0, cy0, c, chip_font, (255, 235, 199, 255),
                              (9, 22, 39, 220), border=(222, 177, 98, 210), pad_x=20, pad_y=13,
                              radius=14, shadow=True, border_width=1.2)
            cx0 += w + 12
        cy0 += 62

    # framed game screenshot showing the real character page + floating score card
    src = Image.open(os.path.join(ROOT, "docs", "screenshot-character.png")).convert("RGB")
    crop = (1080, 20, 2559, 1400)  # 1479 x 1380; keeps the full top buttons of the game panel
    ix, iy, iw = 60, 930, 960
    ih = int(round(iw * (crop[3] - crop[1]) / (crop[2] - crop[0])))
    panel = src.crop(crop).resize((px(iw), px(ih)), Image.LANCZOS).convert("RGBA")
    radius = 26
    pmask = Image.new("L", (CW, CH), 0)
    ImageDraw.Draw(pmask).rounded_rectangle((px(ix), px(iy), px(ix + iw), px(iy + ih)), radius=px(radius), fill=255)
    # shadow under frame
    base = add_shadow(base, pmask, offset=(0, 18), blur=34, opacity=200)
    base.paste(panel, (px(ix), px(iy)), pmask.crop((px(ix), px(iy), px(ix + iw), px(iy + ih))))
    fl = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    ImageDraw.Draw(fl).rounded_rectangle((px(ix), px(iy), px(ix + iw), px(iy + ih)), radius=px(radius),
                                         outline=(248, 213, 140, 245), width=px(2.5))
    base = Image.alpha_composite(base, fl)

    # map the actual floating card region into the framed screenshot
    sc = iw / (crop[2] - crop[0])
    def map_r(rect):
        x, y, w, h = rect
        return (int(round(ix + (x - crop[0]) * sc)), int(round(iy + (y - crop[1]) * sc)),
                int(round(w * sc)), int(round(h * sc)))
    card = map_r((2321, 449, 206, 211))
    win = map_r((2314, 442, 220, 225))
    cx, cy, cw, ch = card
    wx, wy, ww, wh = win

    glow = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    ImageDraw.Draw(glow).rounded_rectangle(
        (px(wx - 5), px(wy - 5), px(wx + ww + 5), px(wy + wh + 5)), radius=px(20),
        outline=(255, 204, 120, 230), width=px(7))
    glow = glow.filter(ImageFilter.GaussianBlur(px(13)))
    base = Image.alpha_composite(base, glow)

    br = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    bd = ImageDraw.Draw(br)
    pad, L = 7, 22
    x0, y0, x1, y1 = wx - pad, wy - pad, wx + ww + pad, wy + wh + pad
    col = (255, 225, 164, 245)
    for (ax, ay, dx, dy) in [(x0, y0, 1, 1), (x1, y0, -1, 1), (x0, y1, 1, -1), (x1, y1, -1, -1)]:
        bd.line((px(ax), px(ay), px(ax + dx * L), px(ay)), fill=col, width=px(3))
        bd.line((px(ax), px(ay), px(ax), px(ay + dy * L)), fill=col, width=px(3))
    base = Image.alpha_composite(base, br)

    pf = sans(25, 750)
    call_text = "实时悬浮评分"
    pw = int(math.ceil(text_width(pf, call_text) / S)) + 44
    pxx = min(ix + iw - 16 - pw, wx + ww - pw + 8)
    pyy = max(iy + 14, wy - 62)
    base, _, ph = pill(base, pxx, pyy, call_text, pf, (30, 23, 13, 255), (248, 212, 138, 255),
                       border=None, pad_x=22, pad_y=11, radius=14, shadow=True)
    tri = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    td = ImageDraw.Draw(tri)
    tcx = px(pxx + pw / 2)
    ty = px(pyy + ph)
    td.polygon([(tcx - px(10), ty - px(1)), (tcx + px(10), ty - px(1)), (tcx, ty + px(12))],
               fill=(248, 212, 138, 255))
    base = Image.alpha_composite(base, tri)

    sp2 = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    sparkle(sp2, wx - 20, wy + 22, 10, (255, 235, 180, 230))
    sparkle(sp2, wx + ww + 16, wy + wh - 28, 8, (255, 235, 180, 210))
    sparkle(sp2, 70, 1320, 9, (255, 235, 180, 150))
    sparkle(sp2, 1015, 1570, 10, (255, 235, 180, 150))
    base = Image.alpha_composite(base, sp2)

    # footer
    foot_font = sans(26, 500)
    foot = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    fdx, fdy = 68, 1850
    fd = ImageDraw.Draw(foot)
    fd.polygon([(px(fdx + 7), px(fdy + 15)), (px(fdx + 16), px(fdy + 6)),
                (px(fdx + 25), px(fdy + 15)), (px(fdx + 16), px(fdy + 24))], fill=(230, 183, 108, 230))
    draw_tracked(foot, (px(fdx + 36), px(fdy)), "解压即用 · 全程本地识别 · 不联网", foot_font, (191, 207, 228, 235))
    base = Image.alpha_composite(base, foot)

    out = base.convert("RGB").resize((W, H), Image.LANCZOS)
    out_path = os.path.join(OUT_DOCS, "cover-short-video-vertical.png")
    out.save(out_path, "PNG", optimize=True)
    out.resize((270, 480), Image.LANCZOS).save(os.path.join(OUT_WORK, "thumb-270x480.jpg"), quality=92)
    print("saved", out_path)


if __name__ == "__main__":
    make_horizontal()
    make_vertical()
