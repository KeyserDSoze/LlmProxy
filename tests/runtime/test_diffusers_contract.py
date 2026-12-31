"""No GPU, PyTorch or third-party package required."""
import importlib.util
import pathlib
import struct
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
PATH = ROOT / "distribution" / "diffusers-runtime" / "contract.py"
spec = importlib.util.spec_from_file_location("llmproxy_diffusers_contract", PATH)
contract = importlib.util.module_from_spec(spec)
spec.loader.exec_module(contract)

DEFAULTS = dict(model=contract.DEFAULT_MODEL_ID, prompt="a mountain",
                size="512x512", n=1, quality="standard",
                response_format="b64_json", steps=20,
                negative_prompt=None, seed=None)


class DiffusersContractTests(unittest.TestCase):
    def test_only_curated_image_models_and_safe_parameters(self):
        contract.validate_parameters(**DEFAULTS)
        for field, bad in {
            "model": "untrusted/remote-code",
            "prompt": "",
            "size": "4096x4096",
            "n": 3,
            "quality": "hd",
            "response_format": "url",
            "steps": 100,
            "guidance_scale": 25.0,
            "negative_prompt": "x" * 1001,
            "seed": -1,
        }.items():
            with self.subTest(field=field), self.assertRaises((ValueError, LookupError)):
                contract.validate_parameters(**(DEFAULTS | {field: bad}))

    def test_png_header_and_exact_dimensions_are_mandatory(self):
        # A structural PNG fixture: sufficient to validate admission metadata,
        # not a semantic image decode. Real GPU smoke tests decode complete PNGs.
        png = (contract.PNG_HEADER + b"\x00\x00\x00\x0dIHDR"
               + struct.pack(">II", 512, 512) + bytes([8, 2, 0, 0, 0]))
        self.assertTrue(contract.png_matches_request(png, 512, 512))
        self.assertFalse(contract.png_matches_request(png, 768, 768))
        self.assertFalse(contract.png_matches_request(b"not an image", 512, 512))
        self.assertFalse(contract.png_matches_request(png + b"x" * (8 * 1024 * 1024), 512, 512))

    def test_fp16_weights_are_preferred_and_nothing_executable_is_downloaded(self):
        names = ["model_index.json", "sd_xl_base_1.0.safetensors", "run.py", "unet/config.json",
                 "unet/diffusion_pytorch_model.safetensors", "unet/diffusion_pytorch_model.fp16.safetensors",
                 "unet/diffusion_pytorch_model.non_ema.safetensors", "unet/diffusion_pytorch_model.bin",
                 "vae/config.json", "vae/diffusion_pytorch_model.safetensors",
                 "vae/diffusion_pytorch_model.fp16.safetensors", "text_encoder/model.safetensors",
                 "text_encoder/model.fp16.safetensors", "tokenizer/vocab.json", "tokenizer/merges.txt",
                 "scheduler/scheduler_config.json", "unet/custom.py", "extra/big.safetensors"]
        self.assertEqual(contract.weight_variant(names), "fp16")
        files = contract.select_files(names)
        self.assertEqual(sorted(files), sorted([
            "model_index.json", "unet/config.json", "unet/diffusion_pytorch_model.fp16.safetensors",
            "vae/config.json", "vae/diffusion_pytorch_model.fp16.safetensors",
            "text_encoder/model.fp16.safetensors", "tokenizer/vocab.json", "tokenizer/merges.txt",
            "scheduler/scheduler_config.json"]))

    def test_plain_and_sharded_weights(self):
        names = ["model_index.json", "unet/diffusion_pytorch_model-00001-of-00002.safetensors",
                 "unet/diffusion_pytorch_model-00002-of-00002.safetensors",
                 "unet/diffusion_pytorch_model.safetensors.index.json", "vae/diffusion_pytorch_model.safetensors"]
        self.assertEqual(contract.weight_variant(names), "")
        self.assertEqual(len(contract.select_files(names)), 5)

    def test_incomplete_or_pickle_only_repositories_are_refused(self):
        for names in (["unet/diffusion_pytorch_model.safetensors"],
                      ["model_index.json", "model.safetensors"],
                      ["model_index.json", "unet/diffusion_pytorch_model.bin"],
                      ["model_index.json", "unet/diffusion_pytorch_model.safetensors", "vae/diffusion_pytorch_model.bin"],
                      ["model_index.json", "unet/diffusion_pytorch_model.fp16.safetensors",
                       "vae/diffusion_pytorch_model.safetensors"]):
            with self.subTest(names=names), self.assertRaises(ValueError):
                contract.select_files(names)

    def test_only_known_pipelines_without_repository_code(self):
        good = {"_class_name": "StableDiffusionXLPipeline", "unet": ["diffusers", "UNet2DConditionModel"],
                "image_encoder": [None, None], "force_zeros_for_empty_prompt": True,
                "safety_checker": ["stable_diffusion", "StableDiffusionSafetyChecker"]}
        contract.check_config(good)
        for bad in ({"_class_name": "ZImagePipeline"}, {"_class_name": ["pipeline", "Mine"]},
                    good | {"unet": ["my_module", "Evil"]}):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                contract.check_config(bad)

    def test_turbo_models_default_to_few_steps_without_guidance(self):
        self.assertEqual(contract.defaults("stabilityai/sdxl-turbo"), (4, 0.0))
        self.assertEqual(contract.defaults("segmind/SSD-1B"), (20, None))


if __name__ == "__main__":
    unittest.main()
