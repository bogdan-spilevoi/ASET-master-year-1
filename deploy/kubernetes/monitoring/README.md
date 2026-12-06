# SmartLost monitoring in local Kind

The optional `monitoring` namespace runs Prometheus, Grafana and kube-state-metrics.
Prometheus collects Kubernetes workload and container metrics and scrapes RabbitMQ
queue depth. The Auth, Listings and Matching APIs send .NET metrics by OTLP over HTTP.
Grafana queries Prometheus and provisions the dashboard from [smartlost.json](smartlost.json).

## Run locally

Start from an existing [SmartLost Kind cluster](../README.md). From the repository root:

```sh
./k8s.sh deploy monitoring
./k8s.sh deploy auth
./k8s.sh deploy listings
./k8s.sh deploy matching
./k8s.sh ui grafana
```

Open [SmartLost Monitoring](http://localhost:3000/d/smartlost-monitoring/smartlost-monitoring).
The monitoring deployment creates the optional `smartlost-metrics-export` ConfigMap.
API processes pick up its endpoint at startup. Roll out the new API images once after
adding monitoring to a running cluster. Matching's migration adds a nullable timestamp
to embedding jobs and is applied by its normal deployment command. An already-updated
cluster only needs `./k8s.sh deploy monitoring` for dashboard changes.

`./k8s.sh ui prometheus` forwards [Prometheus](http://localhost:9090), including
[scrape targets](http://localhost:9090/targets) and [alerts](http://localhost:9090/alerts).
The Services stay internal to Kind, with anonymous view access through the local Grafana
port-forward. Prometheus stores up to two days locally. Replacing its pod starts a new
metrics history. The regular `./k8s.sh stop` leaves monitoring running so you can observe
the application scale down.

Grafana has a limit of 1 CPU and 768 MiB of memory in Kind to handle dashboard
queries during automatic refresh.

## What the metrics measure

| Panel | Source and scope |
| --- | --- |
| Ready and desired replicas, pod restarts | Pods, Deployments and StatefulSets in `smartlost`, from kube-state-metrics. |
| CPU and memory | kubelet container metrics. The local scraper uses the restricted `nodes/metrics` permission and accepts Kind's self-signed kubelet certificate. |
| HTTP traffic | Built-in ASP.NET Core request counts and latency, with status and route templates. Listings readiness requests use the listing read route and contribute to its graph. |
| Database throughput and latency | Completed EF Core commands in the API processes, including work hosted inside the Matching API. Timing for reader commands ends when the reader is returned. Batched SQL counts once. Standalone workers and direct driver commands are outside this metric. |
| RabbitMQ backlog | Ready messages per queue in the `smartlost` virtual host. |
| AI calls | Qwen and DINO round-trip time and outcome from Matching, including timeouts and HTTP 429. CPU and GPU on the inference machine require telemetry from that host. |
| Publication to searchable photo | From the initial live Listings snapshot to the commit that makes the projection and compatible original-photo vector available. Includes cached-vector reuse. Discards backfills and samples with negative elapsed time. The automatic suggestions worker may still be pending. |

## Demonstrate the MOP rule

Listings observes the owner's submitted revision and the revision loaded within the
publication transaction. The database protects that read revision with its optimistic
concurrency token. The monitor observes the result after the transaction completes.

- A matching revision that commits or a stale revision rejected with a conflict
  increments `validated`.
- A stale revision that commits increments `violation`, logs event 2230 and records
  the last violation time. Prometheus fires `SmartLostPublicationRuleViolated` for
  five minutes. Grafana shows the count and active alert.
- Other rejections and failed transactions with insufficient evidence produce no verdict.

### Run the demo

From the repository root, run all checks in sequence or select one for the presentation.

```sh
./deploy/kubernetes/monitoring/stress-test.sh --help
./deploy/kubernetes/monitoring/stress-test.sh all
./deploy/kubernetes/monitoring/stress-test.sh reads
./deploy/kubernetes/monitoring/stress-test.sh reads --requests 500
./deploy/kubernetes/monitoring/stress-test.sh publication
./deploy/kubernetes/monitoring/stress-test.sh violation
./deploy/kubernetes/monitoring/stress-test.sh ai --drafts 3
```

The live tests reuse Auth and Listings forwards on ports 15080 and 15082 when
available. The launcher closes any forwards it starts. Open Grafana separately with
`./k8s.sh ui grafana`. The read and publication load tests use Bombardier. The
controlled violation test uses the repository's .NET SDK and Docker.

| Mode | What to show |
| --- | --- |
| `reads` | Successful Listings requests at up to 20 requests per second. Runs for 15 seconds by default. Pass `--requests N` to send exactly that many requests in `reads` or in the read portion of `all`. Watch **API requests per second**. |
| `publication` | A stale revision gets HTTP 409, then a 15-second load tests the rejection path and increases **Publication verdict totals**. The current revision publishes with HTTP 204. The launcher prints the new listing ID and its initial suggestions status. |
| `violation` | The C# monitor receives a simulated stale commit. The Prometheus fixture verifies that the alert fires and clears after five minutes. |
| `ai` | Each temporary draft queues one Qwen traits job and one DINO embedding job through Listings and Matching. Watch **AI calls by outcome** and **Qwen and DINO call p95**. The latency panel uses successful calls. |

The publication and AI tests share one local account sign-in. Use
`--email` to supply the account name and `--photo` to select a PNG or JPEG.
The default photo is `../tests/img1.png` relative to the repository root.
The new Lost listing stays published so Matching can process the photo for the
dashboard. Allow two collection intervals for the rates to update.

`ai` and `all` accept `--drafts` from 1 to 20, with a default of 3. One draft
queues two jobs through the current inference runtime. The launcher observes each
job until its first result or retry error, up to 150 seconds after queueing the batch.
It then deletes the temporary AI drafts. Grafana shows the actual inference
outcomes, which can include timeouts, failures, or capacity deferrals.
