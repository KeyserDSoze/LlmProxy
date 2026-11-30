"""The song adapter against a fake ACE-Step server: the asynchronous task API becomes one synchronous call.

Needs fastapi, uvicorn, httpx and mutagen (all installed in CI for this test); no GPU and no ACE-Step.
"""
import importlib
import io
import os
import pathlib
import socket
import sys
import threading
import time
import unittest
import wave

try:
    import uvicorn
    from fastapi import FastAPI, Request
    from fastapi.responses import Response
    from fastapi.testclient import TestClient
    import mutagen.id3
    import mutagen.wave
    AVAILABLE = True
except ImportError:  # pragma: no cover - the CI job installs these packages
    AVAILABLE = False

RUNTIME = pathlib.Path(__file__).resolve().parents[2] / "distribution" / "acestep-runtime"
AUDIO = b"\xff\xfb\x90\x00" + bytes(range(256)) * 12


def free_port() -> int:
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return sock.getsockname()[1]


def silent_wav(seconds: float = 0.2) -> bytes:
    buffer = io.BytesIO()
    with wave.open(buffer, "wb") as out:
        out.setnchannels(1)
        out.setsampwidth(2)
        out.setframerate(8000)
        out.writeframes(b"\x00\x00" * int(8000 * seconds))
    return buffer.getvalue()


class FakeAce:
    """Behaves like ACE-Step's REST server: release_task, query_result, then a download."""

    def __init__(self):
        self.reset()
        self.app = FastAPI()
        app = self.app

        @app.get("/health")
        async def health():
            return {"data": {"status": "ok" if self.healthy else "starting"}, "code": 200}

        @app.post("/release_task")
        async def release_task(request: Request):
            self.tasks.append(await request.json())
            return {"data": {"task_id": "task-1", "status": "queued"}, "code": 200}

        @app.post("/query_result")
        async def query_result(request: Request):
            self.polls += 1
            if self.polls <= self.pending_polls:
                return {"data": [{"task_id": "task-1", "status": 0, "result": "[]"}], "code": 200}
            return {"data": [{"task_id": "task-1", "status": self.status, "result": self.result}], "code": 200}

        @app.get("/v1/audio")
        async def download(path: str):
            self.downloads.append(path)
            return Response(self.audio, media_type="audio/mpeg")

    def reset(self):
        self.tasks, self.downloads, self.polls = [], [], 0
        self.healthy, self.pending_polls, self.status, self.audio = True, 2, 1, AUDIO
        self.result = ('[{"file": "/v1/audio?path=%2Ftmp%2Fsong.mp3", "seed_value": "12345,6789", '
                       '"metas": {"duration": 91.5}, "dit_model": "acestep-v15-turbo"}]')


@unittest.skipUnless(AVAILABLE, "fastapi, uvicorn, httpx and mutagen are not installed")
class SongAdapterTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.ace = FakeAce()
        cls.port = free_port()
        cls.server = uvicorn.Server(uvicorn.Config(cls.ace.app, host="127.0.0.1", port=cls.port, log_level="error"))
        threading.Thread(target=cls.server.run, daemon=True).start()
        for _ in range(100):
            if cls.server.started:
                break
            time.sleep(0.05)
        os.environ.update({"ACESTEP_BACKEND_URL": f"http://127.0.0.1:{cls.port}", "ACESTEP_POLL_SECONDS": "0.01",
                           "ACESTEP_STARTUP_PROBE": "0", "ACESTEP_SONG_TIMEOUT_SECONDS": "5"})
        sys.path.insert(0, str(RUNTIME))
        for name in ("server", "contract"):
            sys.modules.pop(name, None)
        cls.server_module = importlib.import_module("server")
        cls.client = TestClient(cls.server_module.app)
        cls.client.__enter__()

    @classmethod
    def tearDownClass(cls):
        cls.client.__exit__(None, None, None)
        cls.server.should_exit = True
        sys.path.remove(str(RUNTIME))

    def setUp(self):
        self.ace.reset()

    def post(self, **body):
        return self.client.post("/v1/audio/songs", json={"model": "ACE-Step/Ace-Step1.5", "style": "deep house, 124 BPM", **body})

    def test_a_song_comes_back_as_audio_with_its_name_seed_and_duration(self):
        reply = self.post(title="Città ferma", lyrics="[Verse]\nUna riga", language="it", duration=120, response_format="mp3")

        self.assertEqual(reply.status_code, 200, reply.text)
        self.assertEqual(reply.headers["content-type"], "audio/mpeg")
        self.assertIn('filename="citta-ferma.mp3"', reply.headers["content-disposition"])
        self.assertIn("filename*=UTF-8''Citt%C3%A0%20ferma.mp3", reply.headers["content-disposition"])
        self.assertEqual((reply.headers["x-audio-seed"], reply.headers["x-audio-duration"], reply.headers["x-audio-format"]), ("12345", "91.50", "mp3"))
        self.assertEqual(reply.headers["cache-control"], "no-store")
        self.assertEqual(self.ace.downloads, ["/tmp/song.mp3"])
        # The asynchronous API was polled until the task finished, then exactly one task was submitted.
        self.assertGreater(self.ace.polls, 2)
        self.assertEqual(len(self.ace.tasks), 1)
        task = self.ace.tasks[0]
        self.assertEqual((task["prompt"], task["lyrics"], task["vocal_language"], task["audio_format"], task["audio_duration"], task["batch_size"]),
                         ("deep house, 124 BPM", "[Verse]\nUna riga", "it", "mp3", 120.0, 1))

    def test_the_title_is_written_into_the_audio_file(self):
        mp3 = self.post(title="Notte di Salsedine")
        self.assertTrue(mp3.content.startswith(b"ID3"))
        tags = mutagen.id3.ID3(fileobj=io.BytesIO(mp3.content))
        self.assertEqual(str(tags["TIT2"]), "Notte di Salsedine")

        self.ace.audio = silent_wav()
        wav = self.post(title="Notte di Salsedine", response_format="wav")
        self.assertEqual(wav.headers["content-type"], "audio/wav")
        self.assertEqual(str(mutagen.wave.WAVE(io.BytesIO(wav.content)).tags["TIT2"]), "Notte di Salsedine")

    def test_audio_is_returned_untouched_when_there_is_no_title_or_it_cannot_be_written(self):
        self.assertEqual(self.post().content, AUDIO)
        # A body that is not a wav file: tagging fails quietly and the song is still delivered.
        self.ace.audio = b"not really a wav file" * 40
        reply = self.post(title="x", response_format="wav")
        self.assertEqual((reply.status_code, reply.content), (200, self.ace.audio))

    def test_no_lyrics_is_an_instrumental_and_the_planner_is_off_unless_asked(self):
        self.post()
        self.assertEqual((self.ace.tasks[0]["lyrics"], self.ace.tasks[0]["thinking"], self.ace.tasks[0]["use_cot_caption"]), ("[Instrumental]", False, False))
        self.post(thinking=True, seed=42, bpm=124, key="A minor")
        planned = self.ace.tasks[1]
        self.assertEqual((planned["thinking"], planned["use_random_seed"], planned["seed"], planned["bpm"], planned["key_scale"]), (True, False, 42, 124, "A minor"))

    def test_a_request_the_contract_refuses_never_reaches_the_music_engine(self):
        for body in ({"style": ""}, {"duration": 5}, {"language": "xx"}, {"response_format": "ogg"}, {"bpm": 10}):
            with self.subTest(body=body):
                reply = self.post(**body)
                self.assertEqual(reply.status_code, 422)
                self.assertEqual(reply.json()["error"]["code"], "invalid_song_request")
        self.assertEqual(self.client.post("/v1/audio/songs", json={"model": "other/model", "style": "x"}).status_code, 404)
        self.assertEqual(self.client.post("/v1/audio/songs", content=b"{bad", headers={"content-type": "application/json"}).status_code, 400)
        self.assertEqual(self.ace.tasks, [])

    def test_a_task_that_failed_is_reported_without_internal_details(self):
        self.ace.status, self.ace.result = 2, "Traceback: /opt/acestep/secret/path CUDA out of memory"
        reply = self.post()
        self.assertEqual((reply.status_code, reply.json()["error"]["code"]), (422, "song_generation_failed"))
        self.assertNotIn("/opt/acestep", reply.text)
        self.assertNotIn("Traceback", reply.text)

    def test_a_file_location_other_than_the_acestep_download_route_is_never_fetched(self):
        for location in ("http://169.254.169.254/latest/meta-data", "/v1/models", "file:///etc/passwd", "//evil.example/v1/audio?x=1"):
            with self.subTest(location=location):
                self.ace.result = '[{"file": "%s"}]' % location
                reply = self.post()
                self.assertEqual((reply.status_code, reply.json()["error"]["code"]), (422, "song_generation_failed"))
        self.assertEqual(self.ace.downloads, [])

    def test_a_finished_task_without_audio_is_a_failure_not_an_empty_file(self):
        for result in ("[]", "{}", "not json"):
            with self.subTest(result=result):
                self.ace.result = result
                self.assertEqual(self.post().json()["error"]["code"], "song_generation_failed")

    def test_a_song_that_never_finishes_ends_with_a_timeout(self):
        self.ace.pending_polls = 10**9
        self.server_module.SONG_TIMEOUT_SECONDS = 0.3
        try:
            reply = self.post()
        finally:
            self.server_module.SONG_TIMEOUT_SECONDS = 5
        self.assertEqual((reply.status_code, reply.json()["error"]["code"]), (504, "song_timeout"))

    def test_health_follows_the_music_engine_and_models_lists_the_one_model(self):
        self.assertEqual(self.client.get("/health").json(), {"status": "ok", "model": "ACE-Step/Ace-Step1.5"})
        self.ace.healthy = False
        self.assertEqual(self.client.get("/health").status_code, 503)
        self.assertEqual(self.client.get("/v1/models").json()["data"][0]["id"], "ACE-Step/Ace-Step1.5")

    def test_an_unreachable_music_engine_is_a_bad_gateway(self):
        original = self.server_module.BACKEND_URL
        self.server_module.BACKEND_URL = "http://127.0.0.1:1"
        try:
            reply = self.post()
        finally:
            self.server_module.BACKEND_URL = original
        self.assertEqual((reply.status_code, reply.json()["error"]["code"]), (502, "music_backend_unavailable"))

    def test_songs_are_made_one_at_a_time(self):
        self.ace.pending_polls = 3
        results = []
        threads = [threading.Thread(target=lambda: results.append(self.post().status_code)) for _ in range(3)]
        for thread in threads:
            thread.start()
        for thread in threads:
            thread.join(10)
        self.assertEqual(results, [200, 200, 200])
        self.assertEqual(len(self.ace.tasks), 3)

    def test_the_real_engine_is_refused_without_a_pinned_model_revision(self):
        original = (self.server_module.BACKEND_URL, self.server_module.MODEL_SHA)
        self.server_module.BACKEND_URL, self.server_module.MODEL_SHA = "", "not-a-sha"
        try:
            with self.assertRaisesRegex(RuntimeError, "pinned model revision"):
                self.server_module._start_backend()
        finally:
            self.server_module.BACKEND_URL, self.server_module.MODEL_SHA = original


if __name__ == "__main__":
    unittest.main()
