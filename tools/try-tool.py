"""Talks to an installed tool as a client does. Used by try-tool.sh."""
import json
import subprocess
import sys


class Client:
    def __init__(self, command, games, state, *options):
        self.process = subprocess.Popen([command, "mcp", "--projects", games, "--state", state, *options], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True)
        self.number = 0
        self.ask("initialize", {"protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "try-tool", "version": "1"}})
        self.send({"method": "notifications/initialized"})

    def send(self, message):
        self.process.stdin.write(json.dumps({"jsonrpc": "2.0", **message}) + "\n")
        self.process.stdin.flush()

    def ask(self, method, parameters):
        self.number += 1
        self.send({"id": self.number, "method": method, "params": parameters})
        while True:
            answer = json.loads(self.process.stdout.readline())
            if answer.get("id") == self.number:
                return answer["result"]

    def close(self):
        self.process.stdin.close()
        assert self.process.wait(30) == 0

    def do(self, tool, **arguments):
        result = self.ask("tools/call", {"name": tool, "arguments": arguments})
        text = result["content"][0]["text"]
        assert not result.get("isError"), f"{tool}: {text}"
        answer = json.loads(text)
        while answer.get("status") == "running":
            answer = self.do("job_wait", job=answer["job"], waitSeconds=300)
        assert answer.get("succeeded") is not False, f"{tool}: {text}"
        print(f"   {tool}: {answer['summary']}")
        return answer


what, command, games, state, older, *newer = sys.argv[1:]
if what == "older":
    # Made from the older engine's own template and packages, then played by a tool that has its own.
    client = Client(command, games, state, "--engine-packages", newer[0])
    client.do("project_create", name="Older")
    client.close()
client = Client(command, games, state)
if what == "make":
    client.do("project_create", name="Tried")
    assert client.do("project_open", name="Tried")["engine"] == older, "a new game gets the engine of the tool"
    client.do("tests_run")
    client.do("play_start", steps=[{"hold": ["Right"], "ticks": 30}])
    client.do("release_build", platform="desktop")
elif what == "older":
    assert client.do("project_open", name="Older")["engine"] == older
    client.do("tests_run")
    client.do("play_start", steps=[{"hold": ["Right"], "ticks": 30, "screenshot": True}, {"tap": {"x": 100, "y": 100}}])
    assert client.do("project_configure", updateEngine=True)["engine"] != older
    client.do("tests_run")
    client.do("play_start", steps=[{"hold": ["Right"], "ticks": 30}])
else:
    opened = client.do("project_open", name="Tried")
    assert opened["engine"] == older and newer[0] in opened["summary"], opened["summary"]
    client.do("tests_run")
    client.do("play_start", steps=[{"hold": ["Right"], "ticks": 30}])
    assert client.do("project_configure", updateEngine=True)["engine"] == newer[0]
    client.do("tests_run")
    client.do("play_start", steps=[{"hold": ["Right"], "ticks": 30}])
client.close()
