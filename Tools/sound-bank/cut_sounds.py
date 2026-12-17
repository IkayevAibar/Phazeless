"""
Cut the game's recorded sounds out of CC0 sound packs: the same result every time from the same packs.

    python Tools/sound-bank/cut_sounds.py <packs folder> [--out Assets/_Phazeless/Resources/Sounds] [--dry]

Needs Python 3 with numpy, and ffmpeg on the PATH (to decode and resample).

What it does, for every kind in recipe.json:
  1. Decodes each source file the recipe names (a regular expression on its path inside the packs
     folder) to 44.1 kHz mono.
  2. Finds the single blows in it. A blow begins where the 1 ms envelope rises 30 dB above the
     file's noise floor, after at least 60 ms of quiet. It ends where it has fallen 50 dB below its
     peak, before the next blow, or at the kind's longest length. A file with no quiet in it (a
     short effect) is one take.
  3. Ranks the takes by how hard they were struck: peak loudness against the loudest blow of the
     same file (one file is one microphone and one setting), plus a little for brightness. Takes
     that clip (flat tops), or that have a second blow inside them, are left out.
  4. Gives each force of the kind its share of the ranking (light the softest third, and so on).
     It takes the recipe's number of takes from the middle of that share (or the longest, if the
     recipe says so), from as many different files as it can.
     A kind may play its takes higher or lower than recorded ("pitch"), and may use takes that
     another kind uses too ("reuse").
  5. Writes them as 16-bit WAV with 3 ms before the onset, a 1 ms fade in and a 20 ms fade out.
     It writes bank.txt (what the game loads, and how: recorded or layered on the made sound) and
     CREDITS.txt (where each one came from).

Treats file names and contents as data only: nothing in a pack is executed.
"""
import argparse, json, os, re, subprocess, sys, wave
import numpy as np

RATE = 44100
FORCES = ['light', 'firm', 'hard', 'heavy']
HERE = os.path.dirname(os.path.abspath(__file__))


def decode(path):
    raw = subprocess.run(['ffmpeg', '-v', 'error', '-i', path, '-ac', '1', '-ar', str(RATE), '-f', 'f32le', '-'],
                         capture_output=True, check=True).stdout
    return np.frombuffer(raw, dtype='<f4').astype(np.float64)


def envelope_db(x, ms=1.0):
    h = max(1, int(RATE * ms / 1000))
    env = np.sqrt(np.convolve(x * x, np.ones(h) / h, 'same')) + 1e-9
    return 20 * np.log10(env)


def onsets(db):
    floor = np.percentile(db, 10)
    found, quiet = [], 0
    for i, v in enumerate(db):
        if v < floor + 12:
            quiet += 1
        elif v > floor + 30 and quiet > 0.06 * RATE:
            found.append(i)
            quiet = 0
        elif v > floor + 30:
            quiet = 0
    return found, floor


def takes_of(x, longest):
    """(start, end) of each single blow, in samples."""
    db = envelope_db(x)
    found, floor = onsets(db)
    if not found:  # a short effect: all of it, from where it begins until it is last heard (50 dB down)
        peak = db.max()
        start = int(np.argmax(db > peak - 40))
        last = int(np.where(db > peak - 50)[0][-1])
        end = min(last + int(0.02 * RATE), start + int(longest * RATE), len(x))
        return [(max(0, start - int(0.003 * RATE)), end)]
    out = []
    for k, on in enumerate(found):
        nxt = found[k + 1] if k + 1 < len(found) else len(x)
        stop = min(nxt - int(0.005 * RATE), on + int(longest * RATE))
        seg = db[on:stop]
        if len(seg) < int(0.02 * RATE):
            continue
        top = on + int(np.argmax(seg))
        below = np.where(db[top:stop] < max(db[top] - 50, floor + 6))[0]
        end = top + below[0] if len(below) else stop
        out.append((max(0, on - int(0.003 * RATE)), min(end + int(0.02 * RATE), stop)))
    return out


def centroid(seg):
    s = seg[:int(0.05 * RATE)]
    if len(s) < 64:
        return 0.0
    X = np.abs(np.fft.rfft(s * np.hanning(len(s)))) ** 2
    f = np.fft.rfftfreq(len(s), 1 / RATE)
    return float((f * X).sum() / max(X.sum(), 1e-20))


def clipped(seg):
    """Flat tops: more than four samples within 0.1 % of the peak."""
    a = np.abs(seg)
    return int((a > 0.999 * a.max()).sum()) > 4


def second_blow(seg):
    """Is there another blow inside it (a rise of 20 dB after the envelope had fallen 25 dB)?"""
    db = envelope_db(seg, 2.0)
    top = int(np.argmax(db))
    low = db[top]
    for v in db[top:]:
        low = min(low, v)
        if low < db[top] - 25 and v > low + 20:
            return True
    return False


def faded(seg):
    s = seg.copy()
    fin, fout = int(0.001 * RATE), min(len(s) // 3, int(0.02 * RATE))
    s[:fin] *= np.linspace(0, 1, fin)
    s[-fout:] *= 0.5 - 0.5 * np.cos(np.linspace(np.pi, 0, fout))
    return s


def write_wav(path, s):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    peak = np.abs(s).max()
    if peak > 0.98:
        s = s * 0.98 / peak
    with wave.open(path, 'wb') as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(RATE)
        w.writeframes((np.clip(s, -1, 1) * 32767).round().astype('<i2').tobytes())


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('packs')
    ap.add_argument('--out', default='Assets/_Phazeless/Resources/Sounds')
    ap.add_argument('--recipe', default=os.path.join(HERE, 'recipe.json'))
    ap.add_argument('--dry', action='store_true', help='only say what would be cut')
    a = ap.parse_args()
    recipe = json.load(open(a.recipe, encoding='utf-8'))
    packs = {p['folder']: p for p in recipe['packs']}
    files = []
    for root, _, names in os.walk(a.packs):
        for n in names:
            rel = os.path.relpath(os.path.join(root, n), a.packs).replace('\\', '/')
            if rel.split('/')[0] in packs and re.search(r'\.(wav|ogg)$', n, re.I) and '__MACOSX' not in rel:
                files.append(rel)
    files.sort()
    decoded = {}
    bank, credits, used = [], [], set()
    for kind, spec in recipe['kinds'].items():
        for group in spec['groups']:
            pattern = re.compile(group['sources'])
            sources = [f for f in files if pattern.search(f)]
            if not sources:
                sys.exit(f'{kind}: no source matches {group["sources"]}')
            takes = []
            for f in sources:
                if f not in decoded:
                    decoded[f] = decode(os.path.join(a.packs, f))
                x = decoded[f]
                cut = takes_of(x, spec.get('longest', 1.0))
                peaks = [np.abs(x[s:e]).max() for s, e in cut]
                loudest = max(peaks) if peaks else 1.0
                for (s, e), p in zip(cut, peaks):
                    seg = x[s:e]
                    if clipped(seg) or (len(cut) > 1 and second_blow(seg)):
                        continue
                    score = 20 * np.log10(p / loudest) + 3 * np.log2(max(centroid(seg), 200) / 2000)
                    takes.append(dict(file=f, start=s, end=e, score=score))
            takes.sort(key=lambda t: t['score'])
            forces = group['forces']
            for n, force in enumerate(forces):
                share = takes[len(takes) * n // len(forces):len(takes) * (n + 1) // len(forces)]
                if group.get('strongest'):
                    share = takes[-max(len(takes) // 3, group['takes']):]
                mid = len(share) // 2
                order = sorted(range(len(share)), key=lambda i: abs(i - mid))
                if spec.get('prefer') == 'longest':
                    order = sorted(range(len(share)), key=lambda i: share[i]['start'] - share[i]['end'])
                chosen, seen = [], set()
                for rounds in (0, 1):
                    for i in order:
                        t = share[i]
                        if len(chosen) >= group['takes'] or (rounds == 0 and t['file'] in seen) or t in chosen:
                            continue
                        if (t['file'], t['start']) in used and not spec.get('reuse'):
                            continue
                        chosen.append(t)
                        seen.add(t['file'])
                if len(chosen) < group['takes']:
                    sys.exit(f'{kind} {force}: {len(chosen)} takes for {group["takes"]}')
                for k, t in enumerate(chosen):
                    used.add((t['file'], t['start']))
                    name = f'{force}_{k + 1}.wav' if force != 'all' else f'take_{k + 1}.wav'
                    path = f'{kind}/{name}'
                    seg = decoded[t['file']][t['start']:t['end']]
                    if spec.get('pitch', 1.0) != 1.0:  # played faster (higher, shorter) or slower
                        n = int(len(seg) / spec['pitch'])
                        seg = np.interp(np.arange(n) * spec['pitch'], np.arange(len(seg)), seg)
                    seg = faded(seg)
                    if not a.dry:
                        write_wav(os.path.join(a.out, path), seg)
                    pack = packs[t['file'].split('/')[0]]
                    bank.append(f"{kind}\t{name}\t{force}\t{spec['mode']}\t{spec.get('gain', 1.0)}")
                    credits.append(f"{path} - from \"{t['file'].split('/')[-1]}\" at {t['start'] / RATE:.2f} s - {pack['author']} - {pack['licence']} - {pack['link']}")
                    print(f'{path:28} {len(seg) / RATE:5.2f} s  score {t["score"]:6.1f}  {t["file"]} @ {t["start"] / RATE:.2f}')
    if a.dry:
        return
    with open(os.path.join(a.out, 'bank.txt'), 'w', encoding='utf-8', newline='\n') as f:
        f.write('# Written by Tools/sound-bank/cut_sounds.py: kind, file, force (or all), recorded or layer, gain of the recording when layered.\n')
        f.write('\n'.join(bank) + '\n')
    with open(os.path.join(a.out, 'CREDITS.txt'), 'w', encoding='utf-8', newline='\n') as f:
        f.write('# Credits for recorded sounds\n\n')
        f.write('Every recording under Resources/Sounds, where it was cut from, who made it, the licence and where it is published.\n')
        f.write('All are CC0 (public domain): credit is not required; we give it anyway. Cut by Tools/sound-bank/cut_sounds.py.\n\n')
        for p in recipe['packs']:
            f.write(f"{p['title']} - {p['author']} - {p['licence']} - {p['link']}\n")
        f.write('\n' + '\n'.join(credits) + '\n')
    total = sum(os.path.getsize(os.path.join(a.out, l.split('\t')[0], l.split('\t')[1])) for l in bank)
    print(f'{len(bank)} clips, {total / 1e6:.1f} MB')


if __name__ == '__main__':
    main()
