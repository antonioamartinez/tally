# Sending telemetry to Grafana Cloud

Tally's OTLP exporter can send traces, metrics and logs straight to Grafana Cloud's OTLP gateway. No collector is needed. Grafana Cloud's free plan needs no credit card and keeps all three for 14 days, which is plenty for a demo.

The app reads everything it needs from the standard OpenTelemetry environment variables, so nothing about Grafana is in the code and no credentials are in the repository.

## 1. Create a stack

Sign up at [grafana.com](https://grafana.com/products/cloud/free-tier/). Signing up creates a stack, which is your hosted Grafana with its own Prometheus, Loki and Tempo behind it.

## 2. Get the endpoint and a token

Sign in to the Grafana Cloud portal, select your stack and choose **Configure** on the **OpenTelemetry** tile. The page shows two things you need:

- the **OTLP endpoint**, which looks like `https://otlp-gateway-prod-<region>.grafana.net/otlp`
- the **Instance ID**, a number

On the same page, generate a token. Grafana creates an access policy for it with the write scopes OTLP needs, then shows a block of environment variables. Copy the values of `OTEL_EXPORTER_OTLP_ENDPOINT` and `OTEL_EXPORTER_OTLP_HEADERS`. You'll only see the token once.

If you make the access policy yourself instead, give it `metrics:write`, `logs:write` and `traces:write`.

To build the header by hand, it is `Authorization=Basic%20` followed by the base64 of `<instance id>:<token>`.

```bash
read -rs GRAFANA_TOKEN   # paste the token; keeps it out of shell history
GRAFANA_INSTANCE_ID=<instance id>
printf 'Authorization=Basic%%20%s\n' "$(printf '%s:%s' "$GRAFANA_INSTANCE_ID" "$GRAFANA_TOKEN" | base64 | tr -d '\n')"
```

```powershell
"Authorization=Basic%20" + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes("${env:GRAFANA_INSTANCE_ID}:${env:GRAFANA_TOKEN}"))
```

The `tr -d '\n'` matters: `base64` ends its output with a newline, and a newline in the header breaks authentication. `%20` is the space after `Basic`, written the way the OTLP spec wants header values encoded; the .NET exporter decodes it. Base64 is not encryption, so treat the header like the token itself.

## 3. Run the app

Put the two values in a file outside the repository, under these names:

```bash
# ~/.config/tally/grafana.env
GRAFANA_OTLP_ENDPOINT=https://otlp-gateway-prod-<region>.grafana.net/otlp
GRAFANA_OTLP_HEADERS=Authorization=Basic%20<base64>
```

If the value Grafana showed has a plain space after `Basic`, write it as `%20` here, so the file needs no quotes.

They aren't the standard `OTEL_EXPORTER_OTLP_*` names on purpose: Docker Compose reads those for its own tracing, so exporting them in your shell would hand your token to Compose's own exporter too.

Then add `compose.grafana.yaml` to the compose stack:

```bash
docker compose --env-file ~/.config/tally/grafana.env -f compose.yaml -f compose.grafana.yaml up --build
```

The override turns on the OTLP exporter, maps the two values onto the standard OpenTelemetry variables inside the container and sets `OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf`, since the gateway takes OTLP over HTTP and the .NET exporter defaults to gRPC. Compose refuses to start if either value is missing. Exporting the two `GRAFANA_` variables in your shell works too, and so does a `.env` file in the repository root, which Compose reads on its own and git ignores.

Without Docker, set the standard variables for the one command:

```bash
set -a; . ~/.config/tally/grafana.env; set +a
Telemetry__Exporter=Otlp OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf \
  OTEL_EXPORTER_OTLP_ENDPOINT="$GRAFANA_OTLP_ENDPOINT" OTEL_EXPORTER_OTLP_HEADERS="$GRAFANA_OTLP_HEADERS" \
  dotnet run --project src/Tally.Web
```

With the endpoint set to the base URL ending in `/otlp`, the exporter adds `/v1/traces`, `/v1/metrics` and `/v1/logs` itself. Metrics go out every 60 seconds by default, so give them a minute before you look.

## 4. Find the data

Open the app (http://localhost:3000 under compose, http://localhost:5080 with `dotnet run`), sign in as `employee@tally.local` and submit a claim, then as `approver@tally.local` and approve it (both use `tally-demo-password`), then open your Grafana and go to **Explore**:

- **Traces:** pick the traces data source and run `{resource.service.name="tally"}`. An approval shows the server span, the `claim.approve` span and the SQL spans under it. To find the trace behind an error, take the 32 characters after `00-` in the problem details `traceId`.
- **Logs:** pick the logs data source and run `{service_name="tally"}`. Logs written during a request carry its trace id and span id, so a log line leads back to its trace.
- **Metrics:** pick the Prometheus data source and search for `tally_claims`. Prometheus names replace the dots with underscores and add unit suffixes, so `tally.claims.submitted` becomes `tally_claims_submitted_total` and ASP.NET Core's request duration becomes `http_server_request_duration_seconds`.

## Pointing the Azure collector at Grafana

The Azure deployment in `infra/azure` runs an OpenTelemetry Collector sidecar that forwards to Application Insights. To send to Grafana Cloud from there as well, `otel-collector.yaml` would gain a `basicauth` extension and an `otlphttp` exporter, with the instance ID and token coming from Container Apps secrets rather than the file:

```yaml
extensions:
  basicauth/grafana:
    client_auth:
      username: ${env:GRAFANA_INSTANCE_ID}
      password: ${env:GRAFANA_TOKEN}

exporters:
  otlphttp/grafana:
    endpoint: ${env:GRAFANA_OTLP_ENDPOINT}
    auth:
      authenticator: basicauth/grafana
```

Then add `basicauth/grafana` to `service.extensions` and `otlphttp/grafana` to each pipeline's exporters.
