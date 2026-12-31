"""Has an assistant make games with the editor's MCP server, alone, and scores what comes out.

Every client gets the same words and nothing else, so that a difference between two of them says
something about the tools. A tool that only one of them can use is a fault of the tool.

usage: trial.py --server <command> --command-line <command> --out <folder> --client <client>
                [--ideas 1,2] [--minutes 25] [--model <name>] [--no-window] [--score-only]

  --server        the MCP server, as one shell-quoted command up to "mcp"
  --command-line  the same operations as commands, used to check the result
  --client        claude, codex, or any command with {prompt} and {config}, where {config} becomes
                  a file with an "mcpServers" entry
  --no-window     do not start the finished game, which opens its window for some seconds

It spends the plan or the credit of the account the client is signed in to.
"""
import argparse
import collections
import json
import os
import pathlib
import platform
import shlex
import shutil
import signal
import subprocess
import sys
import time

HERE = pathlib.Path(__file__).resolve().parent


def client_command(client, model, prompt, config, server):
    chosen = ["--model", model] if model else []
    if client == "claude":
        return ["claude", "-p", prompt, *chosen, "--mcp-config", str(config), "--strict-mcp-config", "--setting-sources", "", "--tools", "",
                "--allowedTools", "mcp__game", "--no-session-persistence", "--output-format", "stream-json", "--verbose"]
    if client == "codex":
        return ["codex", "exec", *chosen, "--json", "--ephemeral", "--skip-git-repo-check", "--sandbox", "read-only",
                "-c", f"mcp_servers.game.command={json.dumps(server[0])}", "-c", f"mcp_servers.game.args={json.dumps(server[1:])}",
                "-c", "mcp_servers.game.default_tools_approval_mode=\"approve\"", "-c", "mcp_servers.game.tool_timeout_sec=330", prompt]
    return [part.replace("{prompt}", prompt).replace("{config}", str(config)) for part in shlex.split(client)]


def run(args, idea, folder):
    if folder.exists():
        shutil.rmtree(folder)
    (folder / "empty").mkdir(parents=True)
    server = [sys.executable, str(HERE / "record.py"), str(folder), *shlex.split(args.server),
              "--projects", str(folder / "games"), "--state", str(folder / "state")]
    config = folder / "mcp.json"
    config.write_text(json.dumps({"mcpServers": {"game": {"command": server[0], "args": server[1:], "timeoutSeconds": 330}}}, indent=2))
    prompt = (HERE / "instructions.txt").read_text() + idea.read_text()

    started = time.time()
    with open(folder / "client.jsonl", "wb") as said, open(folder / "client.err", "wb") as errors:
        client = subprocess.Popen(client_command(args.client, args.model, prompt, config, server), cwd=folder / "empty", stdin=subprocess.DEVNULL,
                                  stdout=said, stderr=errors, start_new_session=True)
        try:
            code = client.wait(args.minutes * 60)
        except subprocess.TimeoutExpired:
            code = "out of time"
            os.killpg(client.pid, signal.SIGTERM)
            try:
                client.wait(20)
            except subprocess.TimeoutExpired:
                os.killpg(client.pid, signal.SIGKILL)
    (folder / "run.json").write_text(json.dumps({"exit": code, "seconds": round(time.time() - started)}))


def messages(file):
    if not file.exists():
        return
    for line in file.read_text(errors="replace").splitlines():
        stamp, _, text = line.partition(" ")
        try:
            yield float(stamp), json.loads(text)
        except ValueError:
            pass


def tokens(file):
    """The last count each client gives of what it used."""
    used = None
    for line in file.read_text(errors="replace").splitlines():
        try:
            usage = json.loads(line).get("usage")
        except (ValueError, AttributeError):
            continue
        if usage:
            used = {name: count for name, count in usage.items() if isinstance(count, int)}
    return used


def operation(args, folder, project, name, arguments=None):
    command = [*shlex.split(args.command_line), "--projects", str(folder / "games"), "--state", str(folder / "score-state"),
               "--project", project, name, json.dumps(arguments or {})]
    try:
        return json.loads(subprocess.run(command, capture_output=True, text=True, timeout=900).stdout)
    except (ValueError, subprocess.TimeoutExpired) as problem:
        return {"error": str(problem)}


def starts(folder, project):
    """Whether the newest desktop package runs for eight seconds from a folder of its own."""
    system = {"Darwin": "osx", "Linux": "linux", "Windows": "win"}[platform.system()]
    packages = sorted((folder / "games" / project / "artifacts").glob(f"*{system}*"), key=os.path.getmtime)
    if not packages:
        return None
    unpacked = folder / "unpacked"
    shutil.rmtree(unpacked, ignore_errors=True)
    unpacked.mkdir()
    subprocess.run(["unzip", "-q", packages[-1], "-d", unpacked] if packages[-1].suffix == ".zip" else ["tar", "-xzf", packages[-1], "-C", unpacked], check=True)
    program = next((file for file in unpacked.rglob("*.Desktop*") if file.is_file() and file.suffix in (".Desktop", ".exe")), None)
    if program is None:
        return False
    game = subprocess.Popen([program], cwd="/", stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                            env={**os.environ, "SDL_AUDIODRIVER": "dummy"})
    time.sleep(8)
    alive = game.poll() is None
    game.kill()
    shutil.rmtree(unpacked)
    return alive


def score(args, idea, folder):
    calls, refused, errors, last = {}, collections.Counter(), [], None
    for stamp, message in messages(folder / "in.jsonl"):
        if message.get("method") == "tools/call":
            calls[message["id"]] = (stamp, message["params"])
            last = message["params"]["name"]
    for _, message in messages(folder / "out.jsonl"):
        result = message.get("result") or {}
        if message.get("id") in calls and (result.get("isError") or "error" in message):
            asked = calls[message["id"]][1]
            text = " ".join(part.get("text", "") for part in result.get("content", [])) or json.dumps(message.get("error"))
            refused[asked["name"]] += 1
            errors.append({"tool": asked["name"], "arguments": json.dumps(asked.get("arguments"))[:600], "answer": text[:600]})

    games = folder / "games"
    projects = [each.name for each in games.iterdir() if each.is_dir() and not each.name.startswith(".")] if games.exists() else []
    tests = operation(args, folder, projects[0], "tests_run") if projects else {}
    outcome = json.loads((folder / "run.json").read_text())
    result = {
        "idea": idea.stem, "client": args.client.split()[0], **outcome,
        "project": projects[0] if projects else None,
        "tests": f"{tests.get('passed', 0)}/{tests.get('passed', 0) + tests.get('failed', 0)}" if "passed" in tests else tests.get("error", "none")[:80],
        "compiles": bool(tests.get("passed") or tests.get("failed")),
        "starts": starts(folder, projects[0]) if projects and not args.no_window else None,
        "calls": len(calls), "refused": sum(refused.values()), "refused by tool": dict(refused.most_common()),
        "used": dict(collections.Counter(asked["name"] for _, asked in calls.values()).most_common()),
        "last call": last, "tokens": tokens(folder / "client.jsonl"), "refusals": errors,
    }
    result["finished"] = result["exit"] == 0 and result["compiles"] and tests.get("succeeded") is True and (result["starts"] is True or args.no_window)
    (folder / "score.json").write_text(json.dumps(result, indent=2))
    return result


def main():
    parser = argparse.ArgumentParser(formatter_class=argparse.RawDescriptionHelpFormatter, description=__doc__)
    for name in ("--server", "--command-line", "--out", "--client"):
        parser.add_argument(name, required=True)
    parser.add_argument("--ideas", default="1,2,3,4,5")
    parser.add_argument("--minutes", type=float, default=25)
    parser.add_argument("--model")
    parser.add_argument("--no-window", action="store_true")
    parser.add_argument("--score-only", action="store_true")
    args = parser.parse_args()

    label = args.client if args.client in ("claude", "codex") else "other"
    rows = []
    for number in args.ideas.split(","):
        idea = next((HERE / "ideas").glob(f"{number.strip()}-*.txt"))
        folder = pathlib.Path(args.out).resolve() / f"{label}-{idea.stem}"
        if not args.score_only:
            run(args, idea, folder)
        rows.append(score(args, idea, folder))

    print("| Idea | Finished | Tests | Package starts | Calls | Refused | By tool | Minutes |\n|---|---|---|---|---|---|---|---|")
    for row in rows:
        print(f"| {row['idea']} | {'yes' if row['finished'] else 'no: ' + str(row['exit'])} | {row['tests']} | {row['starts']} | {row['calls']} "
              f"| {row['refused']} | {', '.join(f'{tool} {count}' for tool, count in row['refused by tool'].items()) or 'none'} | {row['seconds'] / 60:.0f} |")


if __name__ == "__main__":
    main()
