# Checks a log of endure.sh: how many of each really happened, and whether the game carried on.
import re, sys
text = open(sys.argv[1]).read()
taps = re.findall(r'TAP .*?; 2D (\d+), 3D (\d+)', text)
print('touches', len(taps), 'last count', taps[-1] if taps else None, 'one at a time', all(int(a) + int(b) == i + 1 for i, (a, b) in enumerate(taps)))
steps = re.findall(r'DO (pause|resume) at tick (\d+)', text)
print('pauses', len(steps) // 2, 'with the same tick', sum(a[1] == b[1] for a, b in zip(steps[::2], steps[1::2])))
# Up to the first time the app is left, every new size but the first is a rotation.
print('rotations', len(re.findall(r'SIZE \d+x\d+', text.split('LIFE Pause')[1])) - 1)
lives = re.findall(r'LIFE Pause at tick (\d+).*?LIFE Resume at tick (\d+)', text, re.S)
print('left or locked and came back', len(lives) - 1, 'with the same tick', sum(a == b for a, b in lives[1:]))
def after(mark):
    waits = []
    for part in re.split(mark, text)[1:]:
        # The frame that was broken may still be shown, so the first picture that counts is the one from the new device.
        found = re.search(r'READY .*?new device.*?SHOWN (\d+) ms after asking', part, re.S)
        waits.append(int(found[1]) if found else None)
    return waits
for name, mark in (('device losses', r'DO loss'), ('other faults', r'DO fail')):
    waits = after(mark); print(name, len(waits), 'picture back after ms', waits)
ticks = [int(t) for t in re.findall(r'tick (\d+)(?![\d.])', text)]
print('the tick never went back', all(a <= b for a, b in zip(ticks, ticks[1:])), '- gave up', 'GIVING UP' in text)
