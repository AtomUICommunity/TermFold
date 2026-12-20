"""Run the Windows UI suite with a local SSH transport (Python 3, Paramiko, pwsh)."""
import os
import socket
import struct
import subprocess
import tempfile
import threading
from pathlib import Path

import paramiko


class Probe(paramiko.ServerInterface):
    def __init__(self):
        self.ready = threading.Event()

    def check_auth_none(self, username):
        return paramiko.AUTH_SUCCESSFUL if username == "fixture" else paramiko.AUTH_FAILED

    def check_channel_request(self, kind, chanid):
        return paramiko.OPEN_SUCCEEDED if kind == "session" else paramiko.OPEN_FAILED_ADMINISTRATIVELY_PROHIBITED

    def check_channel_exec_request(self, channel, command):
        if command != b"probe":
            return False
        self.ready.set()
        return True


def serve(listener, key, drops):
    for index in range(1, 11):
        sock, _ = listener.accept()
        with paramiko.Transport(sock) as transport:
            transport.add_server_key(key)
            probe = Probe()
            transport.start_server(server=probe)
            channel = transport.accept(10)
            if channel is None or not probe.ready.wait(10):
                raise RuntimeError("No SSH probe")
            channel.settimeout(45)
            channel.sendall(f"CONNECTED_{index}\r\n".encode())
            data = b""
            while b"drop" not in data:
                part = channel.recv(64)
                if not part:
                    raise RuntimeError("Client closed early")
                data += part
            drops.append(index)
            print(f"Disconnecting SSH transport {index}", flush=True)
            # Omit exit-status in both EOF cases and compare with the TCP resets.
            if index == 9:
                sock.shutdown(socket.SHUT_RDWR)
            elif index == 10:
                channel.close()
            else:
                sock.setsockopt(socket.SOL_SOCKET, socket.SO_LINGER, struct.pack("HH", 1, 0))
                sock.close()


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as folder, socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        listener.listen()
        port = listener.getsockname()[1]
        key = paramiko.RSAKey.generate(2048)
        known = Path(folder) / "known_hosts"
        known.write_text(f"[127.0.0.1]:{port} {key.get_name()} {key.get_base64()}\n", encoding="ascii")
        drops = []
        worker = threading.Thread(target=serve, args=(listener, key, drops), daemon=True)
        worker.start()
        env = dict(os.environ, TERMFOLD_VERIFY_SSH_PORT=str(port), TERMFOLD_VERIFY_SSH_KNOWN=str(known))
        subprocess.run(["pwsh", "-NoProfile", "-File", str(Path(__file__).with_name("verify-ui.ps1")),
                        "-Configuration", "Release"], env=env, check=True)
        if drops != list(range(1, 11)):
            raise RuntimeError(f"Unexpected drops: {drops}")
