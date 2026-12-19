"""A small Debug Adapter Protocol client for OpenDream's debugger (OpenDreamRuntime/Procs/DebugAdapter).

The server connects out to us: listen() first, start OpenDreamServer with
--cvar opendream.debug_adapter_launched=<port>, then accept(). Used by regress/cases/od_debugger/driver.py and
by the tests of the VS Code extension (its own repository). No dependencies beyond the standard library.
"""
import json, queue, socket, threading, time


class DapError(Exception):
    pass


class Dap:
    def __init__(self):
        self.listener = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        self.listener.bind(("127.0.0.1", 0))
        self.listener.listen(1)
        self.port = self.listener.getsockname()[1]
        self.sock = None
        self.seq = 0
        self.responses = {}
        self.events = queue.Queue()
        self.cond = threading.Condition()
        self.closed = False
        self.outputs = []  # every output event's text
        self.log = []  # (time, direction, message) for a failing case's report

    def relisten(self):
        """Listen again on the same port: after a world.Reboot() the new server process connects to it"""
        self.listener = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        self.listener.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        self.listener.bind(("127.0.0.1", self.port))
        self.listener.listen(1)

    def reconnect(self, timeout=120):
        """The next server's connection on the same port, with the replies and events of the old one gone"""
        old, self.sock = self.sock, None
        try:
            old and old.close()
        except OSError:
            pass
        self.events = queue.Queue()
        with self.cond:
            self.responses = {}
            self.closed = False
        self.accept(timeout)

    def accept(self, timeout=120):
        self.listener.settimeout(timeout)
        self.sock, _ = self.listener.accept()
        self.sock.settimeout(None)
        self.listener.close()
        threading.Thread(target=self._read, args=(self.sock, self.events), daemon=True).start()

    def _read(self, sock, events):
        buf = b""
        try:
            while True:
                while b"\r\n\r\n" not in buf:
                    chunk = sock.recv(65536)
                    if not chunk:
                        raise ConnectionError
                    buf += chunk
                head, _, buf = buf.partition(b"\r\n\r\n")
                length = next(int(x.split(b":")[1]) for x in head.split(b"\r\n") if x.lower().startswith(b"content-length"))
                while len(buf) < length:
                    chunk = sock.recv(65536)
                    if not chunk:
                        raise ConnectionError
                    buf += chunk
                body, buf = buf[:length], buf[length:]
                msg = json.loads(body.decode("utf-8"))
                self.log.append((time.time(), "<", msg))
                if msg.get("type") == "response":
                    with self.cond:
                        self.responses[msg["request_seq"]] = msg
                        self.cond.notify_all()
                elif msg.get("type") == "event":
                    if msg["event"] == "output":
                        self.outputs.append(msg["body"]["output"])
                    events.put(msg)
        except (ConnectionError, OSError, ValueError):
            pass
        # A connection replaced by reconnect() leaves the new one's state alone
        if sock is self.sock:
            with self.cond:
                self.closed = True
                self.cond.notify_all()
        events.put({"type": "event", "event": "__closed"})

    def send(self, command, arguments=None):
        self.seq += 1
        msg = {"seq": self.seq, "type": "request", "command": command}
        if arguments is not None:
            msg["arguments"] = arguments
        body = json.dumps(msg).encode("utf-8")
        self.log.append((time.time(), ">", msg))
        self.sock.sendall(b"Content-Length: %d\r\n\r\n" % len(body) + body)
        return self.seq

    def request(self, command, arguments=None, timeout=30, ok=True):
        """The response body; raises DapError on failure when ok"""
        seq = self.send(command, arguments)
        deadline = time.time() + timeout
        with self.cond:
            while seq not in self.responses:
                left = deadline - time.time()
                if left <= 0 or self.closed:
                    raise DapError(f"no response to {command} ({'closed' if self.closed else 'timeout'})")
                self.cond.wait(left)
            r = self.responses.pop(seq)
        if ok and not r.get("success"):
            raise DapError(f"{command} failed: {r.get('message')}")
        return r if not ok else (r.get("body") or {})

    def event(self, name, timeout=30, where=None):
        """The next event called name (others are dropped unless they are 'stopped', which fails the wait)"""
        deadline = time.time() + timeout
        while True:
            left = deadline - time.time()
            if left <= 0:
                raise DapError(f"no {name} event in {timeout}s")
            try:
                e = self.events.get(timeout=left)
            except queue.Empty:
                continue
            if e["event"] == name and (where is None or where(e)):
                return e
            if e["event"] == "__closed" and name != "__closed":
                raise DapError(f"connection closed waiting for {name}")
            if e["event"] == "stopped" and name != "stopped":
                raise DapError(f"unexpected stop waiting for {name}: {e.get('body')}")

    def no_event(self, name, seconds):
        """True when no event called name comes in the time"""
        deadline = time.time() + seconds
        while time.time() < deadline:
            try:
                e = self.events.get(timeout=max(0.01, deadline - time.time()))
            except queue.Empty:
                continue
            if e["event"] == name:
                return False
        return True

    def drain(self):
        while not self.events.empty():
            self.events.get_nowait()

    def close(self):
        try:
            self.sock and self.sock.close()
        except OSError:
            pass
