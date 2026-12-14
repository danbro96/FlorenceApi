# FlorenceApi

Self-hosted image-recognition API around Microsoft [Florence-2](https://huggingface.co/microsoft/Florence-2-base-ft): captions, object detection, phrase grounding, segmentation and OCR, over REST and MCP.

Two containers:
- **florence-api** (.NET 11): the public surface. API-key auth, per-key rate limit, input validation, OpenAPI + Scalar, health probes, OpenTelemetry. Forwards each request to the worker.
- **florence-worker** (Python, FastAPI): loads Florence-2, converts it to OpenVINO on first start, and runs inference on the first Intel GPU it finds, else on the CPU.

## Endpoints

Every request is JSON with the image base64-encoded (a bare string or a `data:` URL). Fields are snake_case.

| Endpoint | Returns | Florence-2 task |
|---|---|---|
| `POST /captions` | `caption`. `detail`: `short` (default), `detailed`, `more_detailed` | `<CAPTION>`, `<DETAILED_CAPTION>`, `<MORE_DETAILED_CAPTION>` |
| `POST /detections` | `bboxes` (`[x1, y1, x2, y2]`, pixels) + `labels`. `variant`: `od` (default, COCO labels), `dense` (region captions), `proposal` (class-agnostic) | `<OD>`, `<DENSE_REGION_CAPTION>`, `<REGION_PROPOSAL>` |
| `POST /grounding` | `bboxes` + `labels`: a box per phrase of `text` found in the image | `<CAPTION_TO_PHRASE_GROUNDING>` |
| `POST /segmentations` | Polygon masks for the region `text` describes | `<REFERRING_EXPRESSION_SEGMENTATION>` |
| `POST /ocr` | `text`: all readable text as one string | `<OCR>` |
| `POST /ocr/regions` | `regions` (`text`, `quad`, `box`, `rotation`, `confidence`) + the `image` size | `<OCR_WITH_REGION>` |
| `GET /options` | Loaded model, revision, OpenVINO device, size limit, accepted formats | |

```bash
curl -X POST http://localhost:8080/captions \
  -H "X-API-Key: <key>" \
  -H "content-type: application/json" \
  -d "{\"image\":\"$(base64 -w0 photo.jpg)\",\"media_type\":\"image/jpeg\",\"detail\":\"detailed\"}"
```

Errors are RFC 9457 `application/problem+json` with a `traceId`: `400` invalid input, `413` image too large, `502` worker error, `504` inference timeout.

Anonymous: `/livez`, `/readyz` (pings the worker), `/openapi/v1.json`, `/scalar`, and the browser demo at `/demo.html`.

## MCP

`/mcp` (Streamable HTTP) exposes the same operations as tools for AI agents: `caption`, `detect`, `ground`, `segment`, `ocr`, `ocr_regions`. They call the same handler as REST and return structured content with declared output schemas. A call with an argument name the tool doesn't declare is rejected.

`/mcp` uses the same API key. It is meant for the local network only: a request carrying Cloudflare edge headers (`CF-Ray`, `CF-Connecting-IP`) gets `404`, so don't route `/mcp` through a public tunnel.

## Quick start (local)

```bash
# Worker. The first start downloads and converts the model into ./cache (5–10 min).
docker build -f florence-worker/Dockerfile -t florence-worker .
docker run --rm -p 9000:9000 -v ./cache:/cache --device /dev/dri florence-worker

# API → http://localhost:8080 (demo page at /demo.html)
dotnet run --project src/FlorenceApi
```

Drop `--device /dev/dri` to run on the CPU. The dev API key in `appsettings.json` is `REPLACE_ME_DEV_ONLY_64HEX`; change it before exposing the service.

## Auth & rate limits

Send the key in `X-API-Key` (or `?api_key=`). Keys live in `Auth:ApiKeys`; in production set them by env:

```
Auth__ApiKeys__0__Key=$(openssl rand -hex 32)
Auth__ApiKeys__0__Name=prod
```

The rate limit is a token bucket of `RateLimit:RequestsPerMinute` (default 60), per key name, or per IP for anonymous calls.

## Configuration

API (env vars use `__` as the section delimiter):

| Key | Default | |
|---|---|---|
| `Florence:WorkerUrl` | `http://localhost:9000` | Worker base URL |
| `Florence:MaxImageBytes` | `8388608` | Larger images get `413` |
| `Florence:RequestTimeoutSeconds` | `60` | Worker call timeout, then `504` |
| `Auth:AllowedOrigins` | `[]` | CORS allow-list; empty = off |
| `Depz:ProbeKey` | empty | Enables `/depz`, a dependency report read with `X-Probe-Key` |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | empty | OTLP traces, metrics and logs; empty = off |

Worker:

| Env | Default | |
|---|---|---|
| `MODEL_ID` | `microsoft/Florence-2-base-ft` | Hugging Face model |
| `MODEL_REVISION` | `main` | Pin to a commit SHA for reproducible builds |
| `MODEL_DIR` | `/cache/florence-ov` | Converted model; keep it on a volume |
| `DEVICE` | empty | OpenVINO device (`GPU`, `GPU.1`, `CPU`); empty = first GPU, else CPU |
| `MAX_IMAGE_BYTES` | `8388608` | Enforced again at the worker |

## Docker

CI publishes `danbro96/florence-api` and `danbro96/florence-worker`: `latest` from `main` and `sha-<short>` on every build. [`deploy/compose.yaml`](deploy/compose.yaml) runs both, with settings in [`deploy/.env.example`](deploy/.env.example).

- The worker needs `/dev/dri` and the host's `render` group (`getent group render | cut -d: -f3`) to use an Intel GPU.
- The first start converts the model, so the worker's health check allows 10 minutes. Mount the cache to keep the converted model across restarts.
- The API joins an external network shared with your OTLP collector (`TELEMETRY_NETWORK`, default `telemetry`); create it first with `docker network create telemetry`.
- TLS terminates upstream; both containers serve plain HTTP.

## Tests

```bash
dotnet test FlorenceApi.slnx                                # unit
dotnet test tests/FlorenceApi.IntegrationTests              # in-process, no worker needed
```

Pull requests run unit tests (integration with the `integration` label); pushes to `main` run both before publishing images. CI also syntax-checks the worker.

## License

MIT, see [LICENSE](LICENSE). Third-party:

- Florence-2 model: MIT (Microsoft).
- `florence-worker/ov_florence2_helper.py`: vendored from [openvino_notebooks](https://github.com/openvinotoolkit/openvino_notebooks), Apache-2.0.
