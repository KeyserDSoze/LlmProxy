#!/usr/bin/env python3
"""Inference runtime stand-in whose answers are slow on purpose: the headers (or the whole body) come after N seconds.

Query-less control through the request body / headers so the gateway smoke test can drive it:
  chat/completions:  JSON body field mock_delay_seconds (default 0), mock_status (default 200), stream (SSE) honoured
  audio/songs:       JSON body field mock_delay_seconds; answers 4096 bytes of audio/mpeg
"""
import argparse, json, time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

AUDIO = bytes(range(256)) * 16


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, *args):
        pass

    def _send(self, status, body, content_type="application/json", extra=None):
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body)))
        for name, value in (extra or {}).items():
            self.send_header(name, value)
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        if self.path in ("/health", "/healthz", "/readyz"):
            return self._send(200, b"")
        if self.path == "/v1/models":
            return self._send(200, json.dumps({"object": "list", "data": [{"id": "long-model", "object": "model"}]}).encode())
        self._send(404, b'{"error":"not_found"}')

    def do_POST(self):
        length = int(self.headers.get("Content-Length") or 0)
        raw = self.rfile.read(length) if length else b""
        if self.path.endswith("/v1/audio/songs"):
            time.sleep(float(json.loads(raw or b"{}").get("mock_delay_seconds", 0)))
            return self._send(200, AUDIO, "audio/mpeg", {"Content-Disposition": 'attachment; filename="mock.mp3"', "X-Audio-Seed": "7"})
        try:
            payload = json.loads(raw or b"{}")
        except ValueError:
            return self._send(400, b'{"error":"bad_json"}')
        delay = float(payload.get("mock_delay_seconds", 0))
        status = int(payload.get("mock_status", 200))
        if self.path.endswith("/v1/chat/completions"):
            time.sleep(delay)
            if status != 200:
                return self._send(status, json.dumps({"error": {"message": "mock failure", "type": "server_error", "code": "mock_failure"}}).encode())
            if payload.get("stream"):
                self.send_response(200)
                self.send_header("Content-Type", "text/event-stream")
                self.send_header("Transfer-Encoding", "chunked")
                self.end_headers()
                for piece in (b'data: {"choices":[{"delta":{"content":"hel"}}]}\n\n', b'data: {"choices":[{"delta":{"content":"lo"}}]}\n\n', b"data: [DONE]\n\n"):
                    self.wfile.write(b"%x\r\n%s\r\n" % (len(piece), piece))
                    self.wfile.flush()
                self.wfile.write(b"0\r\n\r\n")
                return
            return self._send(200, json.dumps({"id": "x", "model": payload.get("model"), "choices": [{"message": {"role": "assistant", "content": "hello"}}],
                                              "usage": {"prompt_tokens": 3, "completion_tokens": 2, "total_tokens": 5}}).encode())
        self._send(404, b'{"error":"not_found"}')


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--port", type=int, default=3490)
    args = parser.parse_args()
    ThreadingHTTPServer(("0.0.0.0", args.port), Handler).serve_forever()
