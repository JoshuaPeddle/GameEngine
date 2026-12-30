import re, statistics, sys
for block in open(sys.argv[1]).read().split('== ')[1:]:
    mode, rest = block.split('\n', 1); delays = []; handed = []
    for part in rest.split(' TOUCH at ')[1:]:
        event, given = map(int, re.match(r'(\d+) handed over at (\d+)', part).groups())
        rows = [tuple(map(int, r)) for r in re.findall(r'^L (\d+)\s+(\d+)\s+(\d+)$', part, re.M)]
        shown = [a for _, a, ready in rows if ready >= given and 0 < a < 9e18]
        if shown: delays.append((min(shown) - event) / 1e6); handed.append((given - event) / 1e6)
    if delays: print(f'{mode}: {len(delays)} touches, to the screen {statistics.median(delays):.0f} ms at the median, {min(delays):.0f} to {max(delays):.0f}; handed over after {statistics.median(handed):.0f} ms')
