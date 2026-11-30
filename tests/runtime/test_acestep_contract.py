"""No GPU, PyTorch or third-party package required."""
import importlib.util
import json
import pathlib
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location("llmproxy_acestep_contract", ROOT / "distribution" / "acestep-runtime" / "contract.py")
contract = importlib.util.module_from_spec(spec)
spec.loader.exec_module(contract)

OK = {"style": "deep house, 124 BPM, warm analog bass"}


class SongContractTests(unittest.TestCase):
    def test_a_style_is_enough_and_everything_else_has_a_documented_default(self):
        song = contract.parse_song(OK)
        self.assertEqual(song.style, "deep house, 124 BPM, warm analog bass")
        self.assertEqual((song.lyrics, song.duration, song.language, song.response_format, song.thinking),
                         ("[Instrumental]", 90.0, "en", "mp3", False))
        self.assertTrue(song.instrumental)
        self.assertEqual((song.title, song.bpm, song.key, song.seed), ("", None, None, None))

    def test_lyrics_title_and_every_option_are_kept(self):
        song = contract.parse_song(OK | {"title": " Notte di Salsedine ", "lyrics": "[Verse]\nUna riga", "duration": 120, "language": "IT",
                                         "response_format": "WAV", "thinking": True, "bpm": 124, "key": "A minor", "seed": 7})
        self.assertEqual((song.title, song.lyrics, song.duration, song.language), ("Notte di Salsedine", "[Verse]\nUna riga", 120.0, "it"))
        self.assertEqual((song.response_format, song.thinking, song.bpm, song.key, song.seed), ("wav", True, 124, "A minor", 7))
        self.assertFalse(song.instrumental)

    def test_empty_or_marker_lyrics_mean_an_instrumental(self):
        for lyrics in ("", "   ", "instrumental", "[Instrumental]", "[instrumental]"):
            with self.subTest(lyrics=lyrics):
                self.assertTrue(contract.parse_song(OK | {"lyrics": lyrics}).instrumental)

    def test_auto_language_becomes_the_model_unknown_value(self):
        self.assertEqual(contract.parse_song(OK | {"language": "auto"}).language, "unknown")

    def test_bad_values_are_refused_with_a_message_that_names_the_field(self):
        bad = {
            "style": ["not text"], "title": "x" * 201, "lyrics": "x" * 10001, "duration": 9, "duration ": 601,
            "language": "xx", "response_format": "ogg", "thinking": "yes", "bpm": 29, "bpm ": 301, "bpm  ": 120.5,
            "key": "H sharp", "seed": -1, "seed ": 2**31, "seed  ": True,
        }
        for field, value in bad.items():
            name = field.strip()
            with self.subTest(field=field):
                with self.assertRaises(ValueError) as raised:
                    contract.parse_song(OK | {name: value})
                self.assertIn(name, str(raised.exception))
        for body in ({}, {"style": "  "}, [], "text", None, {"style": "ok", "title": "a\x00b"}):
            with self.subTest(body=body), self.assertRaises(ValueError):
                contract.parse_song(body)
        with self.assertRaises(ValueError):
            contract.parse_song(OK | {"duration": True})

    def test_the_acestep_task_is_one_clip_and_the_planner_only_runs_when_asked(self):
        quiet = contract.to_ace_task(contract.parse_song(OK | {"lyrics": "la la", "response_format": "flac", "duration": 45}))
        self.assertEqual(quiet, {"prompt": OK["style"], "lyrics": "la la", "thinking": False, "vocal_language": "en", "audio_format": "flac",
                                 "audio_duration": 45.0, "batch_size": 1, "use_random_seed": True, "use_cot_caption": False,
                                 "use_cot_language": False, "use_format": False})
        planned = contract.to_ace_task(contract.parse_song(OK | {"thinking": True, "bpm": 100, "key": "C major", "seed": 5}))
        self.assertTrue(planned["thinking"] and planned["use_cot_caption"] and planned["use_cot_language"])
        self.assertEqual((planned["use_random_seed"], planned["seed"], planned["bpm"], planned["key_scale"]), (False, 5, 100, "C major"))

    def test_every_response_format_maps_to_an_acestep_format_and_a_media_type(self):
        self.assertEqual({name: (spec[0], spec[1], spec[2]) for name, spec in contract.FORMATS.items()},
                         {"mp3": ("mp3", "mp3", "audio/mpeg"), "wav": ("wav", "wav", "audio/wav"),
                          "flac": ("flac", "flac", "audio/flac"), "opus": ("opus", "opus", "audio/ogg")})

    def test_the_result_of_a_finished_task_is_read_as_acestep_reports_it(self):
        raw = json.dumps([{"file": "/v1/audio?path=%2Ftmp%2Fa.mp3", "seed_value": "12345,6789", "metas": {"duration": 91.4}}])
        url, clip = contract.parse_ace_result(raw)
        self.assertEqual(url, "/v1/audio?path=%2Ftmp%2Fa.mp3")
        self.assertEqual((contract.first_seed(clip), contract.clip_duration(clip, 90.0)), (12345, 91.4))
        self.assertEqual((contract.first_seed({}), contract.clip_duration({}, 90.0), contract.clip_duration({"metas": {"duration": 0}}, 90.0)), (None, 90.0, 90.0))
        for bad in ("[]", "{}", json.dumps([{"file": ""}]), json.dumps(["x"])):
            with self.subTest(raw=bad), self.assertRaises(ValueError):
                contract.parse_ace_result(bad)

    def test_the_download_name_is_safe_and_keeps_the_real_title_for_clients_that_understand_it(self):
        self.assertEqual(contract.content_disposition("", "mp3"), 'attachment; filename="song.mp3"')
        header = contract.content_disposition("Città ferma / Notte", "wav")
        self.assertIn('filename="citta-ferma-notte.wav"', header)
        self.assertIn("filename*=UTF-8''Citt%C3%A0%20ferma%20Notte.wav", header)
        for hostile in ('../../etc/passwd', 'a"; filename="evil.exe', "x\r\nSet-Cookie: a=b"):
            with self.subTest(title=hostile):
                value = contract.content_disposition(hostile, "mp3")
                self.assertNotIn("\n", value)
                self.assertNotIn("/", value.split("filename=")[1].split(";")[0])
                self.assertEqual(value.count("filename="), 1)
        self.assertEqual(contract.file_stem("日本語"), "song")
        self.assertLessEqual(len(contract.file_stem("a" * 500)), 80)


if __name__ == "__main__":
    unittest.main()
