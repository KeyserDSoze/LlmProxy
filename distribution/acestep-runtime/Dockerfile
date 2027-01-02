# ACE-Step 1.5 song adapter, x86_64 Linux servers with NVIDIA GPUs (CUDA 12.8).
# Experimental: build natively and accept a first generation on the target GPU.
# ACE-Step is MIT licensed; the model repository runs its own modeling code (trust_remote_code) at the pinned revision.
ARG CUDA_VERSION=12.8.1
FROM nvidia/cuda:${CUDA_VERSION}-runtime-ubuntu22.04
ENV DEBIAN_FRONTEND=noninteractive LANG=C.UTF-8 LC_ALL=C.UTF-8 \
    PYTHONDONTWRITEBYTECODE=1 PYTHONUNBUFFERED=1 \
    HF_HOME=/root/.cache/huggingface HF_HUB_OFFLINE=1 TOKENIZERS_PARALLELISM=false
# Several GB are downloaded below: a slow or interrupted transfer is retried instead of failing the whole build.
ARG UV_HTTP_TIMEOUT=300
RUN apt-get -o Acquire::Retries=5 update && apt-get -o Acquire::Retries=5 install -y --no-install-recommends \
      build-essential git curl ca-certificates libsndfile1 libsndfile1-dev ffmpeg \
    && rm -rf /var/lib/apt/lists/*
# The glibc build of uv. The one in the uv image is linked with musl, which takes the first answer of any of the DNS
# servers: on a DGX Spark it failed with "Name does not resolve" for github.com while apt and git worked.
ARG UV_VERSION=0.7.22
RUN curl -fsSL --retry 5 -o /tmp/uv.tar.gz https://github.com/astral-sh/uv/releases/download/${UV_VERSION}/uv-x86_64-unknown-linux-gnu.tar.gz \
    && echo "8379e040fa1828e662968edaa3856aaeb6e1a0a0ec76ef8583096be1f72f19d4  /tmp/uv.tar.gz" | sha256sum -c - \
    && tar -xzf /tmp/uv.tar.gz -C /bin --strip-components=1 && rm /tmp/uv.tar.gz

# Exactly the source that was reviewed: a moving branch would change the engine under a model that "did not change".
ARG ACESTEP_COMMIT=ca1e85fe9430179831e6bc6be790c332190a3866
RUN git init /opt/acestep && cd /opt/acestep \
    && git remote add origin https://github.com/ace-step/ACE-Step-1.5.git \
    && git fetch --depth 1 origin ${ACESTEP_COMMIT} \
    && git checkout --detach FETCH_HEAD \
    && test "$(git rev-parse HEAD)" = "${ACESTEP_COMMIT}"
WORKDIR /opt/acestep
# The lockfile selects torch 2.10.0+cu128 on x86_64.
RUN uv sync --frozen --no-dev --python 3.11 \
    && uv pip install --python /opt/acestep/.venv/bin/python mutagen==1.47.0

WORKDIR /app
COPY contract.py server.py /app/
# The Agent downloads the weights by running "python3" in this image.
ENV ACESTEP_HOME=/opt/acestep PATH=/opt/acestep/.venv/bin:$PATH
EXPOSE 8000
CMD ["/opt/acestep/.venv/bin/python", "-m", "uvicorn", "server:app", "--app-dir", "/app", "--host", "0.0.0.0", "--port", "8000", "--workers", "1"]
