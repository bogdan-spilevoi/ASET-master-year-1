# Laptop inference API

One ASP.NET Core process listens on `http://127.0.0.1:5050`. It runs up to two DINO
embedding requests and one Qwen request concurrently. The two Qwen routes share that slot.
Up to 16 embedding requests can wait in arrival order for at most 30 seconds. Each request
has a three-minute deadline that includes its wait. Run one API instance on the laptop.

The API reads an upload after admitting it, starts the corresponding Release CLI, returns
its JSON and deletes the temporary image. Cancellation or shutdown cancels the wait or
terminates the active child before releasing the slot.

| POST route | Raw request body | Successful response |
| --- | --- | --- |
| `/embeddings` | JPEG or PNG | DINO model ID, preprocessing version, dimensions and normalized vector |
| `/photo-analysis` | JPEG or PNG | Qwen JSON containing `objects` and `uncertainties` |
| `/photo-localization?hint=blue%20bag` | Upright JPEG or PNG | Up to three validated Qwen boxes, with integer edges from 0 to 1000 |

All routes require the `X-Api-Key` header and the matching `image/jpeg` or `image/png` content type. Uploads are limited to 10 MiB and 16 megapixels. The DINO and Qwen runners handle image preprocessing. A missing or incorrect key returns 401. A full DINO queue, an expired DINO queue wait, or a busy Qwen slot returns 429 with `Retry-After: 10`. An unsuccessful model process returns 502.

## Shared API key setup on macOS and Windows

Ask the person running the AI laptop for the team's shared API key and HTTPS tunnel URL. For a new installation, generate a random 32-character alphanumeric key once in a password manager and share it through the team's vault. Every client of that laptop uses the same value. The ngrok account token is a separate credential used by the tunnel agent.

| What runs on your device? | What to configure |
| --- | --- |
| Matching in your own Kind cluster | Set the tunnel URL and shared key in the ignored `deploy/kubernetes/local/matching-ai/.env`. The Kind helper applies both values. |
| Matching with local `dotnet run` | Load the key in the terminal that starts Matching and set the tunnel URL in its local appsettings. |
| The AI API and models | Load the key in the terminal that starts the laptop API and run ngrok on that device. |
| A client of an already configured Matching cluster | The cluster already holds the key. You can call the existing Matching endpoints. |

### 1. Load the key in your terminal

Paste the shared value at the hidden prompt. These commands set the key for the current terminal and its child processes. Repeat this step in a new terminal when starting the API or running a direct probe. Keep the shared value in the password manager and out of Git.

**macOS — Terminal (zsh)**

```zsh
IFS= read -rs 'AiRuntime__ApiKey?Shared AI API key: '
printf '\n'
export AiRuntime__ApiKey
```

**Windows — PowerShell**

```powershell
$secret = Read-Host "Shared AI API key" -AsSecureString
$env:AiRuntime__ApiKey = [System.Net.NetworkCredential]::new("", $secret).Password
```

### 2. Configure the process that uses the key

**Matching in Kubernetes.** Run `./k8s.sh config` from the repository root on the Kind
host. Fill in `base-url` with the HTTPS origin shown by the tunnel and `api-key` with
the shared key in the ignored `deploy/kubernetes/local/matching-ai/.env`. Use
`./k8s.sh up` for the first deployment, or `./k8s.sh deploy matching` to update an
existing cluster. The helper validates both local values and applies them to Secret
`matching-ai-runtime`. Keep the local file when recreating the cluster. For key
rotation, restart the laptop API with the new key, update the file and deploy Matching
in each client cluster. [Kind setup](../../deploy/kubernetes/README.md#matching-ai-configuration)

**Matching with local .NET.** Use the [Matching local development setup](../../src/Services/Matching/README.md#local-development). Set `AiRuntime.BaseUrl` in its local `appsettings.json`. Start Matching from the terminal in step 1 so it inherits `AiRuntime__ApiKey`.

**Laptop hosting the AI API.** Prepare the [DINO](../DINOv3-ViTL16-ONNX/README.md) and [Qwen](../Qwen3-VL-4B-Instruct-ONNX/README.md) CPU models and their local settings. From the repository root in the terminal from step 1, run `cd AIModels`. Restore with `dotnet restore AIModels.slnx --locked-mode` on Windows. On macOS, use `dotnet restore AIModels.slnx -p:NuGetLockFilePath=obj/packages.mac-local.lock.json` for the macOS-specific ONNX dependencies. Then, on either OS:

```sh
dotnet build AIModels.slnx -c Release --no-restore
cd SmartLost.Ai.Api
dotnet run -c Release --no-build -- --urls http://127.0.0.1:5050
```

The API locates each CLI in its sibling project's Release output. Published copies can set `AiRuntime:DinoAssembly` and `AiRuntime:QwenAssembly` to absolute DLL paths. In a second terminal on the laptop, run `ngrok http 5050` with the configured ngrok agent. Keep both processes running.

### 3. Check the key without loading a model

Open a terminal, repeat step 1 if needed, and replace the example origin with the team's actual HTTPS tunnel. On the AI laptop you can also test `http://127.0.0.1:5050/embeddings` directly. These probes intentionally send `text/plain`. The API authenticates the request before checking its content type.

macOS (zsh):

```zsh
printf 'X-Api-Key: %s\n' "$AiRuntime__ApiKey" | curl -sS -o /dev/null -w 'HTTP %{http_code}\n' -X POST -H @- -H 'Content-Type: text/plain' -H 'Content-Length: 0' https://your-tunnel.example/embeddings
```

Windows (PowerShell):

```powershell
"X-Api-Key: $env:AiRuntime__ApiKey" | curl.exe -sS -o NUL -w "HTTP %{http_code}\n" -X POST -H "@-" -H "Content-Type: text/plain" -H "Content-Length: 0" "https://your-tunnel.example/embeddings"
```

**415 means the key was accepted.** A 401 means authentication failed. If the laptop
and tunnel probes return 415 but Kind's Matching receives 401, put the same key in the
ignored local AI file and run `./k8s.sh deploy matching`. For a real Windows inference
test, use `Invoke-RestMethod` with `-InFile`:

```powershell
$result = Invoke-RestMethod -Method Post -Uri "https://your-tunnel.example/embeddings" -Headers @{ "X-Api-Key" = $env:AiRuntime__ApiKey } -ContentType image/jpeg -InFile ".\test.jpg" -TimeoutSec 220
$result.embedding.Count
```

DINO returns 1,024 values for a successful request.

## Connect Matching

For `dotnet run` or Compose, set the following section in Matching's ignored appsettings.
Replace the example origin with your tunnel's HTTPS address and supply the shared key
as `AiRuntime:ApiKey` in the same ignored settings file or as `AiRuntime__ApiKey` in the
process environment. The ngrok agent's account token stays on the laptop.

```json
"AiRuntime": {
  "BaseUrl": "https://your-tunnel.example",
  "CallTimeout": "00:02:00",
  "PhotoDirectory": "/app/ai-photos"
}
```

Development demo endpoints read test photos by listing ID, photo ID and revision from
`PhotoDirectory`. For a local .NET run, set this to an absolute directory on the Matching
machine. Supply a file named `<listing-guid>_<photo-guid>_<revision>.jpg` or `.png`.
HTTP embeddings are stored under an `onnx:` model ID prefix to keep historical simulated
vectors separate. Seed the scenario in a **disposable Matching demo database** if it
needs tasks. The demo seed endpoint replaces all Matching rows.

In Kind, the Deployment reads the URL and key from Secret `matching-ai-runtime` and
mounts optional ConfigMap `matching-ai-test-photos` on every replica. Choose a small
demo JPEG under 1 MiB to fit the ConfigMap. From the repository root, with namespace
`smartlost` already created:

```sh
kubectl --context kind-smartlost-local -n smartlost create configmap matching-ai-test-photos --from-file=10000000-0000-0000-0000-000000000001_10000000-f0f0-0000-0000-000000000001_1.jpg=/path/to/test.jpg
```

After mounting demo photos, use the manual Matching requests for the seeded listing.
The background analysis and embedding workers read uploaded revisions from the private
Listings API. [Matching requests](../../src/Services/Matching/SmartLost.MatchingService.Api/MatchingService.Api.http)
