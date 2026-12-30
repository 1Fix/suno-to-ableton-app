"""Masters a WAV: python master.py IN.wav REFERENCE.wav|- OUT.wav [LUFS]. Needs only numpy.
Removes rumble, moves the tone part of the way to the reference, keeps the deep bass in the middle, then limits."""
import sys, wave, numpy as np

def read(path):
    b = open(path, 'rb').read(); assert b[:4] in (b'RIFF', b'RF64') and b[8:12] == b'WAVE', 'not a WAV'
    p, fmt, data = 12, None, None
    while p + 8 <= len(b):
        k, n = b[p:p+4], int.from_bytes(b[p+4:p+8], 'little')
        if k == b'fmt ': fmt = b[p+8:p+8+n]
        if k == b'data': data = b[p+8:p+8+n] if n < 0xFFFFFFFF else b[p+8:]; break
        p += 8 + n + (n & 1)
    code, ch, rate = (int.from_bytes(fmt[a:c], 'little') for a, c in ((0, 2), (2, 4), (4, 8))); bits = int.from_bytes(fmt[14:16], 'little')
    if code == 0xFFFE: code = int.from_bytes(fmt[24:26], 'little')
    data = data[:len(data) // (bits // 8 * ch) * (bits // 8 * ch)]
    if code == 3: x = np.frombuffer(data, '<f4' if bits == 32 else '<f8').astype(float)
    elif bits == 16: x = np.frombuffer(data, '<i2') / 32768.
    elif bits == 24: u = np.frombuffer(data, 'u1').reshape(-1, 3).astype(np.int32); x = ((u[:, 0] << 8 | u[:, 1] << 16 | u[:, 2] << 24) >> 8) / 8388608.
    else: x = np.frombuffer(data, '<i4') / 2147483648.
    x = x.reshape(-1, ch); return (np.repeat(x, 2, 1) if ch == 1 else x[:, :2]).copy(), rate

def write(path, x, rate):
    d = (np.random.default_rng(1).random(x.shape) - np.random.default_rng(2).random(x.shape))
    v = np.clip(np.round(x * 8388607 + d * .5), -8388608, 8388607).astype('<i4')
    with wave.open(path, 'wb') as w:
        w.setparams((2, 3, rate, 0, 'NONE', '')); w.writeframes(v.reshape(-1, 1).view('u1').reshape(-1, 4)[:, :3].tobytes())

def nice(n):
    """A nearby length that is quick to transform."""
    return min(m * 2 ** max(0, int(np.ceil(np.log2(n / m)))) for m in (1, 3, 5, 9, 15))

def shaped(x, rate, gain):
    """Filters with gain(frequencies), with no change to the phase."""
    n = nice(len(x) + rate); f = np.fft.rfftfreq(n, 1 / rate); g = gain(f)
    return np.stack([np.fft.irfft(np.fft.rfft(c, n) * g, n)[:len(x)] for c in x.T], 1)

def kweight(f):
    z = np.exp(-2j * np.pi * f / 48000)
    a = (1.53512485958697 - 2.69169618940638 * z + 1.19839281085285 * z**2) / (1 - 1.69065929318241 * z + .73248077421585 * z**2)
    return np.abs(a * (1 - 2 * z + z**2) / (1 - 1.99004745483398 * z + .99007225036621 * z**2)) * (f < 24000)

def loudness(x, rate):
    p = np.cumsum(np.vstack([[0, 0], shaped(x, rate, kweight)**2]).sum(1)); n, h = int(.4 * rate), int(.1 * rate)
    i = np.arange(0, len(x) - n, h); m = (p[i + n] - p[i]) / n; L = lambda q: -.691 + 10 * np.log10(q + 1e-12)
    m = m[L(m) > -70]; m = m[L(m) > L(m.mean()) - 10]; return L(m.mean())

def peaks(x, up=4):
    """The highest true peak around every sample."""
    out = np.zeros(len(x)); B, P = 1 << 16, 512
    for c in x.T:
        y = np.pad(c, P)
        for i in range(0, len(c), B):
            s = y[i:i + B + 2 * P]; s = np.pad(s, (0, B + 2 * P - len(s))); F = np.fft.rfft(s); F[-1] *= .5
            u = np.abs(np.fft.irfft(F, len(s) * up) * up).reshape(-1, up).max(1); u = np.maximum(u, np.roll(u, 1))[P:P + B][:len(c) - i]
            out[i:i + len(u)] = np.maximum(out[i:i + len(u)], u)
    return out

def slowest(g, n):
    """The lowest value within n samples either side, then smoothed over the same width, so the gain is always low enough in time."""
    from numpy.lib.stride_tricks import sliding_window_view as win
    w = 2 * n + 1; q = np.pad(g, (n, n + w), constant_values=1.); k = -(-len(q) // w) * w; q = np.pad(q, (0, k - len(q)), constant_values=1.).reshape(-1, w)
    l = np.minimum.accumulate(q, 1).ravel(); r = np.minimum.accumulate(q[:, ::-1], 1)[:, ::-1].ravel(); m = np.minimum(r[:len(g)], l[w - 1:w - 1 + len(g)])
    h = np.hanning(w + 2)[1:-1]; h /= h.sum(); size = nice(len(m) + 2 * w); pad = np.pad(m, n, mode='edge')
    return np.fft.irfft(np.fft.rfft(pad, size) * np.fft.rfft(h, size), size)[2 * n:2 * n + len(g)]

def limit(x, rate, top):
    total = np.ones(len(x))
    for ms, room in ((60, 1.4), (6, 1.), (2, 1.)):
        g = slowest(np.minimum(1, top * room / np.maximum(peaks(x), 1e-9)), int(rate * ms / 1000)); x = x * g[:, None]; total *= g
    return x, total

EDGES = 25 * 2 ** (np.arange(29) / 3)
def tone(x, rate):
    n = 16384; m = x.mean(1); w = np.hanning(n); P = 0; lev = np.array([np.mean(m[i:i+n]**2) for i in range(0, len(m) - n, n)]); keep = lev > lev.max() / 300
    for i, k in zip(range(0, len(m) - n, n), keep):
        if k: P = P + np.abs(np.fft.rfft(m[i:i+n] * w))**2
    f = np.fft.rfftfreq(n, 1 / rate); b = np.array([P[(f >= a) & (f < c)].sum() for a, c in zip(EDGES, EDGES[1:])]); return 10 * np.log10(b / b.sum() + 1e-9)

if __name__ == '__main__':
    x, rate = read(sys.argv[1]); target = float(sys.argv[4]) if len(sys.argv) > 4 else -10.
    print('before: %.1f LUFS, true peak %.1f dBTP, %.1f s, %d Hz' % (loudness(x, rate), 20 * np.log10(peaks(x).max()), len(x) / rate, rate))
    eq = np.zeros(28)
    if sys.argv[2] != '-':
        r, rr = read(sys.argv[2]); off = tone(r, rr) - tone(x, rate); print('reference: %.1f LUFS' % loudness(r, rr))
        off -= np.average(off, weights=np.ones(28)); eq = np.clip(np.convolve(np.pad(off, 1, mode='edge'), [.25, .5, .25], 'valid') * .5, -3, 3); eq -= eq.mean()
        print('tone moves, dB:', ' '.join('%d:%+.1f' % (a * 1.12, v) for a, v in zip(EDGES, eq)))
    mid = np.log(EDGES[:-1] * 2 ** (1 / 6))
    x = shaped(x, rate, lambda f: 10 ** (np.interp(np.log(np.maximum(f, 1)), mid, eq) / 20) / np.sqrt(1 + (24 / np.maximum(f, .1)) ** 8))
    side = shaped((x[:, :1] - x[:, 1:]) / 2, rate, lambda f: 1 / np.sqrt(1 + (90 / np.maximum(f, .1)) ** 4)); m = x.mean(1, keepdims=True); x = np.hstack([m + side, m - side])
    top = 10 ** (-1.05 / 20); gain = target - loudness(x, rate)
    for _ in range(4):
        y, g = limit(x * 10 ** (gain / 20), rate, top); short = target - loudness(y, rate); squash = -20 * np.log10(np.percentile(g, 1))
        if squash > 5: gain -= squash - 5; y, g = limit(x * 10 ** (gain / 20), rate, top); print('stopped short of the target to keep the punch'); break
        if abs(short) < .1: break
        gain += short
    write(sys.argv[3], y, rate); z, _ = read(sys.argv[3])
    print('after: %.1f LUFS, true peak %.2f dBTP, limiter: usual %.1f dB, 1%% of the time over %.1f dB, most %.1f dB' % (loudness(z, rate), 20 * np.log10(peaks(z).max()), -20 * np.log10(np.median(g)), -20 * np.log10(np.percentile(g, 1)), -20 * np.log10(g.min())))
