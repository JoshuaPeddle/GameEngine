#!/usr/bin/env python3
"""Checks that a folder holds the tool's packages of one version and nothing else, each complete.

usage: tools/check-tool-packages.py <folder> <package id> <version>
"""
import io
import os
import re
import sys
import zipfile

PLATFORMS = ["linux-arm64", "linux-x64", "osx-arm64", "osx-x64", "win-arm64", "win-x64"]
ENGINE_PACKAGES = 5


def contents(package):
    """Every file in a package, those of the packages inside it included."""
    with zipfile.ZipFile(package) as archive:
        for name in archive.namelist():
            data = archive.read(name)
            yield name, data
            if name.endswith(".nupkg"):
                for inner, inside in contents(io.BytesIO(data)):
                    yield f"{name}!{inner}", inside


def problems(package, own_id, version, folders):
    files = dict(contents(package))
    description = next(data for name, data in files.items() if "/" not in name and name.endswith(".nuspec")).decode("utf-8-sig")
    named = re.search(r"<id>(.*?)</id>", description).group(1)
    if named != own_id:
        yield f"it calls itself {named}"
    if not files.get("licenses/ModelContextProtocol.txt"):
        yield "it lacks the licence text of the MCP library"
    if own_id.endswith(tuple(PLATFORMS)):
        if not any(re.search(r"/libSkiaSharp\.(so|dylib|dll)$", name) for name in files):
            yield "it has no native library for drawing"
        engines = [name for name in files if re.search(rf"/engine-packages/GameEngine\.[^/!]*\.{re.escape(version)}\.nupkg$", name)]
        if len(engines) != ENGINE_PACKAGES:
            yield f"it has {len(engines)} engine packages and not {ENGINE_PACKAGES}"

    # .NET keeps its text in two bytes a letter, so a folder is looked for in both forms.
    written = [folder.encode(form) for folder in folders for form in ("utf-8", "utf-16-le")]
    for name, data in files.items():
        if name.endswith(".pdb"):
            yield f"it contains symbols: {name}"
        if any(folder in data for folder in written):
            yield f"{name} says in whose folder it was built"


def main():
    folder, package_id, version = sys.argv[1:]
    ids = [package_id] + [f"{package_id}.{platform}" for platform in PLATFORMS]
    expected = {f"{one}.{version}.nupkg": one for one in ids}
    found = set(os.listdir(folder))
    wrong = [f"{name} is missing" for name in sorted(expected.keys() - found)] + [f"{name} does not belong here" for name in sorted(found - expected.keys())]

    # On GitHub's machines everyone's home folder is the same, and other people's libraries name it.
    folders = [os.path.dirname(os.path.dirname(os.path.abspath(__file__)))]
    if not os.environ.get("GITHUB_ACTIONS"):
        folders.append(os.path.expanduser("~"))
    for name in sorted(expected.keys() & found):
        wrong += [f"{name}: {problem}" for problem in problems(os.path.join(folder, name), expected[name], version, folders)]

    print("\n".join(wrong) if wrong else f"All {len(expected)} packages of {version} are complete, and there is nothing else.")
    sys.exit(bool(wrong))


main()
