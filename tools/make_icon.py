# AstroPhotoChecker のアイコン（青系統）
# 必要なもの: Python 3 と Pillow (pip install pillow)
# hdmi_capture_cs のアイコン（角丸の紺の背景・水色に光る線で描いたモニター・後ろにずらした枠・画面の星）と
# 同じ色と形で、画面の中に渦巻き銀河を置く。SynScanControl の tools/make_icon.py と同じく、
# 元の画像を描き替えるのではなく、1024px で一から描いて縮小する。
import math, os, random, sys
from PIL import Image, ImageDraw, ImageFilter

S = 4                      # 描画は 1024px (= 256 x 4) で行い、縮小して滑らかにする
N = 256 * S


def sc(v):
    return int(round(v * S))


def lerp(a, b, t):
    return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(len(a)))


# ---- 色（hdmi_capture_cs のアイコンから取った青系統）----
BG_TOP = (20, 31, 52)       # 背景（上）
BG_BOT = (10, 16, 30)       # 背景（下）
SCREEN = (22, 35, 59)       # 画面の中
LINE = (57, 192, 252)       # モニターの線（水色）
LINE_GLOW = (60, 170, 255)
ECHO = (57, 160, 230)       # 後ろの枠
STAR = (225, 235, 250)
ARM_IN = (215, 238, 255)    # 銀河の腕（中心寄り）
ARM_OUT = (110, 175, 235)   # 銀河の腕（外側）
CORE = (255, 255, 255)


def rounded_mask(size, box, r):
    m = Image.new('L', size, 0)
    ImageDraw.Draw(m).rounded_rectangle(box, r, fill=255)
    return m


def make():
    img = Image.new('RGBA', (N, N), (0, 0, 0, 0))

    # 背景（角丸・上から下へ暗くなる）
    grad = Image.new('RGBA', (N, N))
    gd = ImageDraw.Draw(grad)
    for y in range(N):
        gd.line([(0, y), (N, y)], fill=lerp(BG_TOP, BG_BOT, y / N) + (255,))
    img.paste(grad, (0, 0), rounded_mask((N, N), (0, 0, N - 1, N - 1), sc(54)))

    # モニター（hdmi_capture_cs と同じ大きめの画面）
    mx0, my0, mx1, my1 = 12, 40, 190, 164
    r = 14

    # 後ろにずらした枠（奥ほど薄く）
    layer = Image.new('RGBA', (N, N), (0, 0, 0, 0))
    ld = ImageDraw.Draw(layer)
    for k, a in ((3, 60), (2, 100), (1, 150)):
        dx, dy = 13 * k, 12 * k
        ld.rounded_rectangle((sc(mx0 + dx), sc(my0 + dy), sc(mx1 + dx), sc(my1 + dy)), sc(r), outline=ECHO + (a,), width=sc(3))
    img.alpha_composite(layer)

    # 画面
    scr = Image.new('RGBA', (N, N), (0, 0, 0, 0))
    ImageDraw.Draw(scr).rounded_rectangle((sc(mx0), sc(my0), sc(mx1), sc(my1)), sc(r), fill=SCREEN + (255,))
    img.alpha_composite(scr)

    # 星
    st = Image.new('RGBA', (N, N), (0, 0, 0, 0))
    sd = ImageDraw.Draw(st)
    stars = [(30, 58, 1.6), (58, 54, 1.2), (150, 58, 1.4), (174, 70, 1.8), (176, 104, 1.2), (28, 100, 1.1),
             (32, 142, 1.5), (78, 152, 1.2), (138, 150, 1.6), (170, 140, 1.0), (118, 54, 1.0), (162, 122, 1.1)]
    for x, y, rr in stars:
        sd.ellipse((sc(x - rr), sc(y - rr), sc(x + rr), sc(y + rr)), fill=STAR + (210,))
    img.alpha_composite(st)

    # ---- 渦巻き銀河（画面の中央、傾けた円盤に 2 本の腕）----
    gal = Image.new('RGBA', (N, N), (0, 0, 0, 0))
    d = ImageDraw.Draw(gal)
    cx, cy = 101, 102
    tilt = math.radians(-25)
    squash = 0.52
    ct, stt = math.cos(tilt), math.sin(tilt)

    def pt(rad, th):
        x = rad * math.cos(th)
        y = rad * math.sin(th) * squash
        return sc(cx + x * ct - y * stt), sc(cy + x * stt + y * ct)

    rnd = random.Random(7)
    for arm in range(2):
        for i in range(1500):
            t = rnd.random()
            th = arm * math.pi + t * 1.55 * 2 * math.pi + rnd.gauss(0, 0.10)
            rad = 6 + t * 58 + rnd.gauss(0, 2.2 + 4 * t)
            x, y = pt(rad, th)
            col = lerp(ARM_IN, ARM_OUT, t)
            a = int(235 * (1 - t) ** 0.5)
            dot = sc(0.5 + 0.9 * (1 - t) * rnd.random() + 0.35)
            d.ellipse((x - dot, y - dot, x + dot, y + dot), fill=col + (a,))

    # 中心核（ふんわり光る楕円）
    core = Image.new('RGBA', (N, N), (0, 0, 0, 0))
    cd = ImageDraw.Draw(core)
    for rr, a in ((24, 45), (16, 90), (10, 170), (5, 255)):
        x0, y0 = pt(0, 0)
        cd.ellipse((x0 - sc(rr), y0 - sc(rr * 0.72), x0 + sc(rr), y0 + sc(rr * 0.72)), fill=CORE + (a,))
    core = core.filter(ImageFilter.GaussianBlur(sc(3)))

    # 画面の外にはみ出さないように切り抜く
    clip = rounded_mask((N, N), (sc(mx0 + 3), sc(my0 + 3), sc(mx1 - 3), sc(my1 - 3)), sc(r - 3))
    def clipped(im):
        a = im.split()[3]
        im.putalpha(Image.composite(a, Image.new('L', (N, N), 0), clip))
        return im

    # 光らせる
    glow_src = Image.new('RGBA', (N, N), (0, 0, 0, 0))
    ImageDraw.Draw(glow_src).rounded_rectangle((sc(mx0), sc(my0), sc(mx1), sc(my1)), sc(r), outline=LINE_GLOW + (255,), width=sc(6))
    img.alpha_composite(glow_src.filter(ImageFilter.GaussianBlur(sc(5))))
    img.alpha_composite(clipped(gal.filter(ImageFilter.GaussianBlur(sc(2.5)))))
    img.alpha_composite(clipped(gal))
    img.alpha_composite(clipped(core))

    # モニターの線とスタンド
    ol = Image.new('RGBA', (N, N), (0, 0, 0, 0))
    od = ImageDraw.Draw(ol)
    od.rounded_rectangle((sc(mx0), sc(my0), sc(mx1), sc(my1)), sc(r), outline=LINE + (255,), width=sc(5))
    midx = (mx0 + mx1) / 2
    od.rectangle((sc(midx - 4), sc(my1 + 2), sc(midx + 4), sc(my1 + 18)), fill=LINE + (255,))
    od.rounded_rectangle((sc(midx - 26), sc(my1 + 16), sc(midx + 26), sc(my1 + 22)), sc(3), fill=LINE + (255,))
    img.alpha_composite(ol)

    return img.resize((256, 256), Image.LANCZOS)


if __name__ == '__main__':
    # 使い方: python tools/make_icon.py [--preview]
    #   AstroPhotoChecker.App/AppIcon.ico (16〜256 px) を作り直す。--preview で各サイズを並べた見本 (tools/icon_preview.png) も作る
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    icon = make()
    sizes = [16, 24, 32, 48, 64, 128, 256]
    ico = os.path.join(root, 'AstroPhotoChecker.App', 'AppIcon.ico')
    icon.save(ico, format='ICO', sizes=[(s, s) for s in sizes])
    print('saved', ico)
    if '--preview' in sys.argv:
        prev = [256, 64, 48, 32, 24, 16]
        W = sum(prev) + 20 * (len(prev) + 1)
        sheet = Image.new('RGBA', (W, 2 * (256 + 40)), (255, 255, 255, 255))
        ImageDraw.Draw(sheet).rectangle((0, 256 + 40, W, 2 * (256 + 40)), fill=(32, 32, 32, 255))
        x = 20
        for s in prev:
            im = icon.resize((s, s), Image.LANCZOS)
            for row in (0, 1):
                sheet.alpha_composite(im, (x, row * (256 + 40) + 20 + (256 - s) // 2))
            x += s + 20
        p = os.path.join(root, 'tools', 'icon_preview.png')
        sheet.save(p)
        print('saved', p)
