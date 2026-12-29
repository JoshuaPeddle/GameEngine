#!/usr/bin/env python3
"""Count repeated scene boilerplate. usage: count-scripting-friction.py [repository root]"""
import pathlib
import re
import sys

ROOT = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else pathlib.Path(__file__).parent.parent)
PATTERNS = {
    "AddComponent calls": r"\.AddComponent[<(]",
    "GetComponent calls": r"\.GetComponent<",
    "GetEntityWithTag calls": r"\.GetEntityWithTag\(",
    "AddAction calls": r"\.AddAction\(",
    "MapActionToComponent calls": r"\.MapActionToComponent[<(]",
    "directions mapped one at a time": r"=> \w+\.(?:Up|Down|Left|Right) = ",
    "contact tag comparisons": r"\.(?:A|B)\.Tag",
    "fields caching Initialize arguments": r"private (?:[\w.]+\.)?(?:EntityManager|Assets|AudioSystem\??|Action<Scene\??>\??) \w+(?: = null!)?;",
    "\"has not been initialized\" guards": r"has not been initialized",
    "manifests loaded": r"new Assets\(|\?\?= new\(\"assets",
    "private sprite or label builders": r"private[\w ]* (?:Entity|CText) (?:Create)?(?:Sprite|Label|Text|Body|Pooled\w*)\(",
    "private centre helpers": r"Vec2 Cent(?:re|er)(?:Of)?\(",
    "radians to degrees by hand": r"180 ?/ ?Math\.PI",
    "\"Active = false\"": r"\.Active = false",
    "countdowns": r"Math\.Max\(0, *[\w.]+ - (?:deltaSeconds|dt)|-= *(?:deltaSeconds|dt)\b",
    "elapsed-time counters": r"\+= *(?:\(float\))?(?:deltaSeconds|dt)\b",
    "easing toward a target": r"Math\.Min\(1, *(?:deltaSeconds|dt) *\*",
}

files = sorted((ROOT / "GameEngine.Demo").glob("Scene*.cs"))
template = ROOT / "templates/game/src/GameTemplate/MainScene.cs"
if template.exists():
    files.append(template)
sources = {path: path.read_text(encoding="utf-8-sig") for path in files}
print(f"{len(files)} files, {sum(len(text.splitlines()) for text in sources.values())} lines")
for name, pattern in PATTERNS.items():
    counts = [len(re.findall(pattern, text)) for text in sources.values()]
    print(f"{name}: {sum(counts)} in {sum(count > 0 for count in counts)} files")
