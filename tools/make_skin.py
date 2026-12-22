"""Make skin.bin, the small shapes of skin for engine/skin.cpp: tiles of creases, pores, lips and colour. Needs NumPy.

It goes into the benchmark copy beside the source, or into build/ if there is none. Every release has the file already.
"""
from pathlib import Path

import numpy as np

N, MM = 1024, 40.0                      # dots, and the size they cover
PX = MM / N
rng = np.random.default_rng(7)
fy, fx = np.meshgrid(np.fft.fftfreq(N, PX), np.fft.fftfreq(N, PX), indexing='ij')       # waves per mm
y, x = np.meshgrid(np.arange(N) * PX, np.arange(N) * PX, indexing='ij')

def noise(size, width=.6, along=1.0):
    """Smooth random field with features of this size in mm; average 0, spread 1."""
    f = np.hypot(fx * along, fy) * size
    g = np.exp(-(np.log(np.maximum(f, 1e-6)) / width) ** 2); g[0, 0] = 0
    z = np.fft.ifft2(np.fft.fft2(rng.standard_normal((N, N))) * g).real
    return z / z.std()

def blur(z, mm):
    return np.fft.ifft2(np.fft.fft2(z) * np.exp(-2 * (np.pi * mm) ** 2 * (fx ** 2 + fy ** 2))).real

def cells(across, down, px, py, jitter=.9):
    """Distance to the nearest and second nearest of scattered points, in cells."""
    ox, oy = rng.random((2, down, across)) * jitter + (1 - jitter) / 2
    u, v = px / MM * across, py / MM * down
    iu, iv = np.floor(u).astype(int), np.floor(v).astype(int)
    a = np.full(u.shape, 9.); b = a.copy()
    for j in range(-2, 3):
        for i in range(-2, 3):
            cu, cv = iu + i, iv + j
            d = np.hypot(cu + ox[cv % down, cu % across] - u, cv + oy[cv % down, cu % across] - v)
            b = np.where(d < a, a, np.minimum(b, d)); a = np.minimum(a, d)
    return a, b

def creases(size, stretch=1.0, bend=.16, width=.42):
    """Soft plates with valleys between them."""
    wx, wy = noise(size * 4) * size * bend, noise(size * 4) * size * bend
    n = round(MM / size)
    a, b = cells(n, round(n / stretch), x + wx, y + wy)
    return -np.exp(-((b - a) / width) ** 2) - .35 * a * a

def layer(h):
    k = 2j * np.pi; H = np.fft.fft2(h)
    sx, sy = np.fft.ifft2(H * k * fx).real, np.fft.ifft2(H * k * fy).real
    return np.stack([sx, sy, sx * sx + sy * sy, h], -1)

# creases: plates of two sizes, deeper in some places than others, over softer unevenness
deep = np.clip(.8 + .4 * noise(6), .1, 1.8)
fine = np.clip(.8 + .4 * noise(3), .1, 1.8)
grain = .050 * deep * creases(1.3, 1.2) + .022 * fine * creases(.7, 1.1) + .016 * noise(2.2) + .008 * noise(1.0) + .003 * noise(.45)
grain = blur(grain, .04)

# pores: few, of all sizes, some nearly closed
def dents(n, r0, r1):
    z = np.zeros((N, N)); pts = rng.random((n, 2)) * MM
    for px, py in pts:
        r, d = r0 + (r1 - r0) * rng.random() ** 2, rng.random() ** 1.5; t, e = rng.random() * np.pi, 1 + .6 * rng.random()
        m = int(r * 4 / PX) + 2; cx, cy = int(px / PX), int(py / PX)
        j, i = np.mgrid[cy - m:cy + m + 1, cx - m:cx + m + 1]
        dx, dy = i * PX - px, j * PX - py; p, q = dx * np.cos(t) + dy * np.sin(t), (dy * np.cos(t) - dx * np.sin(t)) * e
        np.minimum.at(z, (j % N, i % N), -d * r * .55 * np.exp(-((p * p + q * q) / (r * r)) ** 1.0))
    return z
pores = blur(dents(900, .07, .2), .03)

# lips: long creases side by side that join and fade out
def lips():
    w = noise(7) * .35 + noise(2.5) * .08
    a, b = cells(26, 4, x + w, y + noise(6) * .8)
    c, d = cells(52, 8, x + w, y + noise(5) * .6)
    big = -np.exp(-((b - a) / .30) ** 2) * np.clip(.75 + .4 * noise(6), .1, 1.6); small = -np.exp(-((d - c) / .34) ** 2) * np.clip(.7 + .4 * noise(3), .1, 1.5)
    return blur(.17 * big - .10 * a * a + .06 * small + .010 * noise(1), .07)
lip = lips()

# colour: faint blotches of blood, and a few small brown spots. Used at a larger size
blood = .6 * noise(14) + .35 * noise(5) + .2 * noise(1.8)
spots = np.zeros((N, N))
for px, py in rng.random((70, 2)) * MM:
    r = .25 + .55 * rng.random() ** 2.5; m = int(r * 3 / PX) + 2; cx, cy = int(px / PX), int(py / PX)
    j, i = np.mgrid[cy - m:cy + m + 1, cx - m:cx + m + 1]
    d = np.hypot(i * PX - px, j * PX - py) / r
    np.maximum.at(spots, (j % N, i % N), rng.random() ** 1.5 * np.exp(-d ** 3))
spots = blur(spots, .12) * np.clip(1 + .35 * noise(1.2), 0, 2)
colour = np.stack([spots, blood / blood.std(), noise(7), noise(2.2)], -1)

layers = [layer(grain), layer(pores), layer(lip), colour]
root = Path(__file__).resolve().parent.parent
to = (root / 'benchmark/game' if (root / 'benchmark/game').is_dir() else root / 'build') / 'skin.bin'
to.parent.mkdir(exist_ok=True)
with open(to, 'wb') as f:           # each layer with its smaller versions
    for l in layers:
        while True:
            f.write(np.float16(l).tobytes())
            if len(l) == 1: break
            l = (l[::2, ::2] + l[1::2, ::2] + l[::2, 1::2] + l[1::2, 1::2]) / 4
print(to)
