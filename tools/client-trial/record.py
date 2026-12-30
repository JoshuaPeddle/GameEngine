"""Sits between a client and a server that talk over stdio, and writes down what is said.

usage: record.py <folder> <server command...>
"""
import os
import signal
import subprocess
import sys
import threading
import time


def copy(source, target, file):
    with open(file, "ab", buffering=0) as log:
        for line in iter(source.readline, b""):
            log.write(b"%.3f " % time.time() + line)
            try:
                target.write(line)
                target.flush()
            except OSError:
                break
    try:
        target.close()
    except OSError:
        pass


folder, command = sys.argv[1], sys.argv[2:]
os.makedirs(folder, exist_ok=True)
with open(os.path.join(folder, "server.log"), "ab") as errors:
    server = subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=errors)
signal.signal(signal.SIGTERM, lambda *_: server.terminate())
threading.Thread(target=copy, args=(sys.stdin.buffer, server.stdin, os.path.join(folder, "in.jsonl")), daemon=True).start()
copy(server.stdout, sys.stdout.buffer, os.path.join(folder, "out.jsonl"))
sys.exit(server.wait())
