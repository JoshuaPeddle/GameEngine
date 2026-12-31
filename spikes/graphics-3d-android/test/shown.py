# Keeps the part of a SurfaceFlinger --timestats dump about this app, and counts the time between pictures on the screen.
import re, sys
for block in re.split(r'\n(?=layerName|uid)', sys.stdin.read().replace('\r', '')):
    found = re.search(r'(present2present[^\n]*)\n([^\n]*ms=[^\n]*)', block)
    if 'proof3d' not in block or not found: continue
    bins = [(int(a), int(n)) for a, n in re.findall(r'(\d+)ms=(\d+)', found[2]) if int(n)]
    for line in re.findall(r'^(?:layerName|totalFrames|droppedFrames|lateAcquireFrames|badDesiredPresentFrames)[^\n]*', block, re.M): print('   raw', line)
    print('   raw', found[1], ' '.join(f'{a}ms={n}' for a, n in bins))
    print(f'  screen: {sum(n for _, n in bins)} pictures, {sum(n for a, n in bins if a > 25)} more than 25 ms after the one before')
