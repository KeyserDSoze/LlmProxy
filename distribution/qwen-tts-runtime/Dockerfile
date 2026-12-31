# Experimental Qwen3-TTS adapter, amd64 NVIDIA. On ARM64/GB10 use Dockerfile.arm64.
# The CUDA libraries come with the torch wheels; model weights are downloaded separately by the Node Agent.
FROM python:3.11-slim-bookworm
ENV PYTHONDONTWRITEBYTECODE=1 PYTHONUNBUFFERED=1 HF_HOME=/root/.cache/huggingface HF_HUB_OFFLINE=1
ARG TORCH_INDEX=https://download.pytorch.org/whl/cu128
RUN apt-get update && apt-get install -y --no-install-recommends libsndfile1 sox && rm -rf /var/lib/apt/lists/*
RUN python -m pip install --no-cache-dir torch==2.10.0 torchaudio==2.10.0 --index-url ${TORCH_INDEX}
RUN python -m pip install --no-cache-dir qwen-tts==0.1.1 fastapi==0.116.1 uvicorn==0.35.0
WORKDIR /app
COPY contract.py server.py /app/
EXPOSE 8000
CMD ["uvicorn", "server:app", "--host", "0.0.0.0", "--port", "8000", "--workers", "1"]
